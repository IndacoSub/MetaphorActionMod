"""Assemble and execute the shipped hooks in an x64 emulator with synthetic objects."""

from dataclasses import dataclass, replace
from itertools import product
from pathlib import Path
import struct
import unittest

from keystone import Ks, KS_ARCH_X86, KS_MODE_64
from unicorn import Uc, UC_ARCH_X86, UC_HOOK_CODE, UC_MODE_64, UC_PROT_READ, UC_PROT_EXEC
from unicorn.x86_const import (
    UC_X86_REG_EFLAGS, UC_X86_REG_RAX, UC_X86_REG_RBX, UC_X86_REG_RCX, UC_X86_REG_RDX,
    UC_X86_REG_RDI, UC_X86_REG_RSI, UC_X86_REG_R8, UC_X86_REG_R9, UC_X86_REG_R10, UC_X86_REG_R11,
    UC_X86_REG_R12, UC_X86_REG_R13, UC_X86_REG_R14, UC_X86_REG_R15, UC_X86_REG_RBP, UC_X86_REG_RIP, UC_X86_REG_RSP,
    UC_X86_REG_XMM0, UC_X86_REG_XMM1, UC_X86_REG_XMM2, UC_X86_REG_XMM3, UC_X86_REG_XMM4, UC_X86_REG_XMM5,
)


CODE, WORLD_SLOT, WORLD, MANAGER = 0x100000, 0x200000, 0x300000, 0x301000
POLICY = WORLD_SLOT + 0x100
# The shared policy word has an independent bit for each enabled damage policy.
PERSONAL, COMPANION_ZERO, COMPANION_ONE = 1, 2, 4
BLOCK_FORCED_SQUAD, FORCE_SQUAD_AMBUSH = 8, 16
LEADER, FOLLOWER, ENEMY, ENEMY_TABLE = 0x410000, 0x420000, 0x500000, 0x710000
MEMBERS, MEMBER_TABLE, FIELD_RETURN = 0x302000, 0x720000, 0x14065D7F7
SECOND_ENEMY = ENEMY + 0x1000
STACK, FRAME = 0x602000, 0x603000
MAX_I32 = (1 << 31) - 1
LOW_WORD = (1 << 32) - 1
GAUGE_STORE = bytes.fromhex("2B C2 89 87 E0 36 00 00")
DAMAGE_STORE = bytes.fromhex("89 9D 00 01 00 00")
HP_SUBTRACTION = bytes.fromhex("8B CB 3B C3 0F 42 C8 2B C1")
FIELD_GUARD_BRANCH = bytes.fromhex("0F 85 EA 0D 00 00")
ENCOUNTER_DECISION = bytes.fromhex("4584FF75134584F6750E4584E475094584ED750484C0741432DBEB0B"
                                   "33C9E8551E0300440FB6F04584F6740233ED")
ENCOUNTER_QUEUE = bytes.fromhex("4584F60F851E01000084DB74314889742438488D8F80280000C744243002000000BA41000000"
                                "C5F810442430C5F81187D8540000")
MOD = Path(__file__).resolve().parents[1] / "mod"


@dataclass(frozen=True)
class Hit:
    gauge: int = 9
    damage: int = 20
    stored: int | None = None
    saved_damage: int = 150
    selected_damage: int = 398
    actor: int = LEADER
    player: int = LEADER
    target: int = ENEMY
    vtable: int = ENEMY_TABLE
    world: int = WORLD
    manager: int = MANAGER
    policy: int = PERSONAL


class FieldHookFixture(unittest.TestCase):
    @classmethod
    def assemble(cls, program, continuation):
        source = (MOD / program).read_text(encoding="utf-8")
        at_guard = program == "CompanionDamage/CompanionHook.asm"
        source = source.replace("@LEADER_HIT@", (MOD / "LeaderHit.asm").read_text(encoding="utf-8"))
        source = source.replace("@MEMBER_HIT@", (MOD / "MemberHit.asm").read_text(encoding="utf-8"))
        source = source.replace("@MEMBER_MISS@", "original" if at_guard else "leader")
        source = source.replace("@ATTACKER@", "rdx" if at_guard else "r14")
        source = source.replace("@RETURN_STACK_OFFSET@", "0x200" if at_guard else "0x208")
        source = source.replace("@FIELD_WORLD@", hex(WORLD_SLOT)).replace("@ENEMY_VTABLE@", hex(ENEMY_TABLE))
        source = source.replace("@MEMBER_VTABLE@", hex(MEMBER_TABLE)).replace("@FIELD_RETURN@", hex(FIELD_RETURN))
        source = source.replace("@POLICY@", hex(POLICY)).replace("@PERSONAL@", str(PERSONAL))
        source = source.replace("@COMPANION_ZERO@", str(COMPANION_ZERO)).replace("@COMPANION_ONE@", str(COMPANION_ONE))
        source = source.replace("@COMPANION_ENABLED@", str(COMPANION_ZERO | COMPANION_ONE))
        lines = (line.split(";", 1)[0].strip() for line in source.splitlines())
        # Keystone and Reloaded's FASM use different spellings for sized memory operands.
        asm = "\n".join(line.replace("dword [", "dword ptr [") for line in lines if line and line != "use64")
        machine_code, _ = Ks(KS_ARCH_X86, KS_MODE_64).asm(asm, CODE, as_bytes=True)
        cls.original_entry = CODE + len(machine_code)
        cls.code = machine_code + continuation

    def setUp(self):
        self.cpu = Uc(UC_ARCH_X86, UC_MODE_64)
        for base, length in [(CODE, 0x2000), (WORLD_SLOT, 0x1000), (WORLD, 0x3000), (ENEMY, 0x4000), (0x600000, 0x5000),
                             (LEADER, 0x4000), (FOLLOWER, 0x4000)]:
            self.cpu.mem_map(base, length)
        self.cpu.mem_write(CODE, self.code)
        self.cpu.mem_protect(CODE, 0x2000, UC_PROT_READ | UC_PROT_EXEC)

    def prepare_hit(self, hit, flags):
        stored = hit.gauge if hit.stored is None else hit.stored
        for address, pointer in [(WORLD_SLOT, hit.world), (WORLD + 0x20, hit.manager), (MANAGER, hit.player),
                                 (ENEMY, hit.vtable), (SECOND_ENEMY, hit.vtable)]:
            self.cpu.mem_write(address, struct.pack("<Q", pointer))
        gauge = struct.pack("<i", stored)
        saved = struct.pack("<i", hit.saved_damage)
        self.cpu.mem_write(ENEMY + 0x36E0, gauge)
        self.cpu.mem_write(FRAME + 0x100, saved)
        self.cpu.mem_write(POLICY, struct.pack("<I", hit.policy))
        if isinstance(hit, CompanionHit):
            self.cpu.mem_write(hit.actor, struct.pack("<Q", hit.member_vtable))
            self.cpu.mem_write(hit.actor + 0xA08, struct.pack("<I", hit.actor_gate))
            self.cpu.mem_write(hit.actor + 0x3168, struct.pack("<I", hit.actor_kind))
            self.cpu.mem_write(STACK + 0x1E8, struct.pack("<Q", hit.return_address))
            self.cpu.mem_write(MANAGER + 0x58, struct.pack("<QQ", hit.roster_start, hit.roster_end))
            self.cpu.mem_write(MEMBERS, b"".join(struct.pack("<Q", actor) for actor in (*hit.roster, 0)))

        registers = {
            UC_X86_REG_RAX: 0x3100000000 | (hit.gauge & LOW_WORD),
            UC_X86_REG_RBX: hit.selected_damage & LOW_WORD,
            UC_X86_REG_RDX: 0x5400000000 | (hit.damage & LOW_WORD),
            UC_X86_REG_RDI: hit.target, UC_X86_REG_R14: hit.actor,
            UC_X86_REG_R10: 0xF123456789ABCDE0,
            UC_X86_REG_R11: 0xFEDCBA9876543210, UC_X86_REG_RBP: FRAME,
            UC_X86_REG_RSP: STACK, UC_X86_REG_EFLAGS: flags,
        }
        for register, value in registers.items():
            self.cpu.reg_write(register, value)
        return registers, gauge, saved


class ForcedEncounterHookTests(FieldHookFixture):
    enemy_roster = 0x800000
    max_enemies = 4096
    incoming_caller = FIELD_RETURN + 0x420
    precheck_entry = CODE + 0x800
    native_decision = CODE + 0x1000
    no_field_damage = native_decision + 0x2C
    queue_entry = CODE + 0x1200
    action_call = queue_entry + len(ENCOUNTER_QUEUE)
    normal_reaction = queue_entry + 0x3E
    player_table, array_table, action_table = 0x730000, 0x740000, 0x750000
    counters = ("redirected", "forced", "field_rule", "leader_action_41", "guard_r15", "guard_r14", "guard_r12",
                "enemy_action_35", "category_rejected", "native_ambush", "action_unverified", "leader_unverified",
                "world_unverified", "field_transition", "enemy_roster_unverified", "attacker_unregistered", "hit_flag_unverified")

    @classmethod
    def setUpClass(cls):
        values = {
            "FIELD_WORLD": WORLD_SLOT,
            "PLAYER_VTABLE": cls.player_table, "ENCOUNTER_ARRAY_VTABLE": cls.array_table,
            "ENCOUNTER_ACTION_VTABLE": cls.action_table, "NO_FIELD_DAMAGE": cls.no_field_damage,
            "POLICY": POLICY, "BLOCK_FORCED_SQUAD": BLOCK_FORCED_SQUAD, "FORCE_SQUAD_AMBUSH": FORCE_SQUAD_AMBUSH,
            "AMBUSH_MODE_MASK": BLOCK_FORCED_SQUAD | FORCE_SQUAD_AMBUSH,
        }
        values.update({f"{name.upper()}_COUNTER": POLICY + 8 + index * 16 for index, name in enumerate(cls.counters)})
        # Reloaded runs the displaced test/branch and then the original continuation.
        hook = cls.assemble_encounter("ForcedEncounterHook.asm", CODE, values, f"jmp {cls.native_decision:#x}")
        precheck = cls.assemble_encounter("EncounterPrecheck.asm", cls.precheck_entry, values)
        cls.precheck_end = cls.precheck_entry + len(precheck)
        hooks = hook.ljust(cls.precheck_entry - CODE, b"\xcc") + precheck
        decision = hooks.ljust(cls.native_decision - CODE, b"\xcc") + ENCOUNTER_DECISION
        cls.code = decision.ljust(cls.queue_entry - CODE, b"\xcc") + ENCOUNTER_QUEUE

    @classmethod
    def assemble_encounter(cls, name, address, values, tail=""):
        folder = MOD / "NoForcedSquadBattle"
        source = (folder / name).read_text(encoding="utf-8")
        source = source.replace("@ENCOUNTER_CONTEXT@", (folder / "EncounterContext.asm").read_text(encoding="utf-8"))
        for token, value in values.items():
            source = source.replace(f"@{token}@", hex(value))
        lines = (line.split(";", 1)[0].strip() for line in source.splitlines())
        # FASM assembles a local label into an IP-relative memory operand.
        asm = "\n".join(line.replace("dword [", "dword ptr [").replace("qword [", "qword ptr [")
                        .replace("byte [", "byte ptr [")
                        .replace("[no_field_damage_address]", "[rip]").replace("dq ", ".quad ")
                        for line in lines if line and line != "use64")
        machine_code, _ = Ks(KS_ARCH_X86, KS_MODE_64).asm(asm + "\n" + tail, address, as_bytes=True)
        return machine_code

    def setUp(self):
        super().setUp()
        self.cpu.mem_map(self.enemy_roster, self.max_enemies * 8)
        self.cpu.mem_map(LEADER + 0x4000, 0x2000)

    def assert_counted(self, name, caller):
        counts = self.cpu.mem_read(POLICY + 8, len(self.counters) * 16)
        expected = b"".join(struct.pack("<QQ", 1, caller) if counter == name else bytes(16) for counter in self.counters)
        self.assertEqual(counts, expected)

    def prepare_context(self, caller, policy, *, world=WORLD, manager=MANAGER, leader=LEADER,
                        flags=0x82, roster=(ENEMY,), roster_start=None, roster_end=None, player_table=None):
        begin = self.enemy_roster if roster_start is None else roster_start
        end = begin + len(roster) * 8 if roster_end is None else roster_end
        for address, pointer in [
            (WORLD_SLOT, world), (WORLD + 0x20, manager), (MANAGER, leader), (STACK + 0xC8, caller),
            (LEADER, self.player_table if player_table is None else player_table),
            (MANAGER + 0x18, begin), (MANAGER + 0x20, end),
        ]:
            self.cpu.mem_write(address, struct.pack("<Q", pointer))
        if roster:
            self.cpu.mem_write(self.enemy_roster, struct.pack(f"<{len(roster)}Q", *roster))
        self.cpu.mem_write(POLICY, struct.pack("<Q", policy) + bytes(len(self.counters) * 16))
        self.cpu.mem_write(WORLD + 8, struct.pack("<I", flags))

    def verify_request(self, *, suppressed=False, forced=False, weaker=False, tier=2, active_action=0, bl=1,
                       caller=incoming_caller, policy=BLOCK_FORCED_SQUAD, enemy_table=ENEMY_TABLE,
                       array_table=None, action_count=256, object_pointer=FOLLOWER, action_table=None,
                       guard_r15=0, guard_r14=0, guard_r12=0, reported=None, **context):
        self.prepare_context(caller, policy, **context)
        for address, pointer in [
            (ENEMY, enemy_table), (LEADER + 0x2888, self.array_table if array_table is None else array_table),
            (LEADER + 0x2AA0, object_pointer), (FOLLOWER, self.action_table if action_table is None else action_table),
        ]:
            self.cpu.mem_write(address, struct.pack("<Q", pointer))
        for address, value in [(LEADER + 0x2890, action_count), (ENEMY + 0x3778, tier)]:
            self.cpu.mem_write(address, struct.pack("<I", value))
        registers = {
            UC_X86_REG_RAX: 0xFFFF0073A1230000 | active_action, UC_X86_REG_RBX: 0x12345600 | bl, UC_X86_REG_RCX: 0x33333333,
            UC_X86_REG_RDX: 0x44444444, UC_X86_REG_RSI: ENEMY, UC_X86_REG_RDI: LEADER,
            UC_X86_REG_RBP: 71, UC_X86_REG_R10: 0x12345678, UC_X86_REG_R11: 0x87654321,
            UC_X86_REG_R12: guard_r12, UC_X86_REG_R13: 0x654300 | int(weaker),
            UC_X86_REG_R14: guard_r14, UC_X86_REG_R15: guard_r15,
            UC_X86_REG_RSP: STACK, UC_X86_REG_EFLAGS: 0x202,
        }
        for register, value in registers.items():
            self.cpu.reg_write(register, value)

        overridden = suppressed or forced
        entry = self.no_field_damage if overridden else self.native_decision
        end = self.native_decision + len(ENCOUNTER_DECISION)
        # A previous subcase may have translated the current stop address as a normal block.
        self.cpu.ctl_flush_tb()
        self.cpu.emu_start(CODE, entry, count=5 * self.max_enemies + 160)
        self.assertEqual(self.cpu.reg_read(UC_X86_REG_RIP), entry)
        if suppressed:
            registers[UC_X86_REG_RBX] &= ~0xff
        for register, value in registers.items():
            self.assertEqual(self.cpu.reg_read(register), value)

        self.cpu.emu_start(entry, end, count=22)
        self.assertEqual(self.cpu.reg_read(UC_X86_REG_RIP), end)
        native_ambush = not any((weaker, active_action, guard_r15, guard_r14, guard_r12))
        self.assertEqual(self.cpu.reg_read(UC_X86_REG_RBX) & 0xff, bl if forced or (native_ambush and not suppressed) else 0)
        self.assertEqual(self.cpu.reg_read(UC_X86_REG_RBP), 0 if overridden or native_ambush or guard_r14 else 71)
        self.assert_counted("redirected" if suppressed else "forced" if forced else reported, caller)

    def test_default_never_and_always_use_the_native_damage_paths(self):
        for policy, weaker in product((0, BLOCK_FORCED_SQUAD, FORCE_SQUAD_AMBUSH), (False, True)):
            with self.subTest(policy=policy, weaker=weaker):
                self.verify_request(policy=policy | PERSONAL, weaker=weaker,
                                    suppressed=not weaker and policy == BLOCK_FORCED_SQUAD,
                                    forced=weaker and policy == FORCE_SQUAD_AMBUSH,
                                    reported={BLOCK_FORCED_SQUAD: "category_rejected",
                                              FORCE_SQUAD_AMBUSH: "native_ambush"}.get(policy))

    def test_uses_the_stock_decision_for_nonfield_or_unverified_actors(self):
        rejected = (
            ("leader_unverified", {"leader": FOLLOWER}), ("leader_unverified", {"player_table": MEMBER_TABLE}),
            ("field_transition", {"flags": 0x83}), ("world_unverified", {"world": 0}),
            ("world_unverified", {"world": WORLD + 1}), ("world_unverified", {"manager": 0}),
            ("world_unverified", {"manager": 0x800000000000}), ("hit_flag_unverified", {"bl": 0}),
            ("attacker_unregistered", {"roster": (FOLLOWER,)}),
            ("enemy_roster_unverified", {"roster": ()}), ("enemy_roster_unverified", {"roster_start": 0}),
            ("enemy_roster_unverified", {"roster_start": self.enemy_roster + 1}),
            ("enemy_roster_unverified", {"roster_end": self.enemy_roster + 1}),
            ("enemy_roster_unverified", {"roster_end": self.enemy_roster - 8}),
            ("enemy_roster_unverified", {"roster_end": 0x800000000000}),
            ("enemy_roster_unverified", {"roster_end": self.enemy_roster + 8 * (self.max_enemies + 1)}),
        )
        for policy, (reason, case) in product((BLOCK_FORCED_SQUAD, FORCE_SQUAD_AMBUSH), rejected):
            with self.subTest(policy=policy, case=case):
                self.verify_request(policy=policy, weaker=policy == FORCE_SQUAD_AMBUSH, reported=reason, **case)

    def test_incoming_hits_use_membership_not_the_outgoing_caller_or_enemy_vtable(self):
        self.verify_request(policy=FORCE_SQUAD_AMBUSH, weaker=True, forced=True, enemy_table=ENEMY_TABLE + 8,
                            roster=(FOLLOWER,) * (self.max_enemies - 1) + (ENEMY,), action_count=0x42)
        self.verify_request(policy=BLOCK_FORCED_SQUAD, suppressed=True, caller=self.incoming_caller + 8)
        self.verify_request(policy=FORCE_SQUAD_AMBUSH, weaker=True, roster=(FOLLOWER,),
                            reported="attacker_unregistered")

    def test_native_ambush_branch_prepares_action_41_with_the_attacker(self):
        context = LEADER + 0x54D8
        for policy, weaker, queues in ((FORCE_SQUAD_AMBUSH, True, True), (BLOCK_FORCED_SQUAD, False, False),
                                      (0, True, False), (0, False, True)):
            with self.subTest(policy=policy, weaker=weaker):
                self.verify_request(policy=policy, weaker=weaker,
                                    forced=policy == FORCE_SQUAD_AMBUSH, suppressed=policy == BLOCK_FORCED_SQUAD)
                self.cpu.mem_write(context, bytes(16))
                stop = self.action_call if queues else self.normal_reaction
                self.cpu.emu_start(self.queue_entry, stop, count=20)
                self.assertEqual(self.cpu.reg_read(UC_X86_REG_RIP), stop)
                if queues:
                    self.assertEqual(self.cpu.reg_read(UC_X86_REG_RCX), LEADER + 0x2880)
                    self.assertEqual(self.cpu.reg_read(UC_X86_REG_RDX), 0x41)
                    self.assertEqual(self.cpu.mem_read(context, 4), struct.pack("<I", 2))
                    self.assertEqual(self.cpu.mem_read(context + 8, 8), struct.pack("<Q", ENEMY))
                else:
                    self.assertEqual(self.cpu.mem_read(context, 16), bytes(16))

    def test_always_uses_the_native_category_even_if_the_actor_tier_is_different(self):
        for tier in (0, 1, 2, 3, 0xffffffff):
            with self.subTest(tier=tier):
                self.verify_request(policy=FORCE_SQUAD_AMBUSH, weaker=True, tier=tier, forced=True)
        self.verify_request(weaker=True, policy=FORCE_SQUAD_AMBUSH | BLOCK_FORCED_SQUAD)

    def test_other_native_guards_take_precedence_in_both_modes(self):
        for policy, guard in product((BLOCK_FORCED_SQUAD, FORCE_SQUAD_AMBUSH),
                                     ("guard_r15", "guard_r14", "guard_r12", "active_action")):
            with self.subTest(policy=policy, guard=guard):
                reported = "enemy_action_35" if guard == "active_action" else guard
                self.verify_request(policy=policy, weaker=policy == FORCE_SQUAD_AMBUSH, reported=reported, **{guard: 1})

    def test_a_replacement_requires_a_verified_live_encounter_action(self):
        for policy, case in product((BLOCK_FORCED_SQUAD, FORCE_SQUAD_AMBUSH), (
            {"array_table": 0}, {"action_count": 0x41}, {"object_pointer": 0}, {"action_table": 0},
        )):
            with self.subTest(policy=policy, case=case):
                self.verify_request(policy=policy, weaker=policy == FORCE_SQUAD_AMBUSH, reported="action_unverified", **case)

    def test_early_prechecks_report_the_original_branch_and_preserve_registers(self):
        for policy, caller, action in product((0, BLOCK_FORCED_SQUAD, FORCE_SQUAD_AMBUSH),
                                              (FIELD_RETURN, self.incoming_caller), (0, 1)):
            with self.subTest(policy=policy, caller=caller, action=action):
                self.prepare_context(caller, policy)
                registers = {UC_X86_REG_RAX: 0x33333300 | action, UC_X86_REG_R11: 0x4455, UC_X86_REG_RDI: LEADER,
                             UC_X86_REG_RDX: 0x2345, UC_X86_REG_R10: 0x1234,
                             UC_X86_REG_RSI: ENEMY, UC_X86_REG_RSP: STACK, UC_X86_REG_EFLAGS: 0x246}
                for register, value in registers.items():
                    self.cpu.reg_write(register, value)
                self.cpu.emu_start(self.precheck_entry, self.precheck_end, count=120)
                self.assertEqual(self.cpu.reg_read(UC_X86_REG_RIP), self.precheck_end)
                for register, value in registers.items():
                    self.assertEqual(self.cpu.reg_read(register), value)
                reported = ("leader_action_41" if action else "field_rule") if policy else None
                self.assert_counted(reported, caller)


class UiPartOpacityTests(FieldHookFixture):
    callback = CODE + 0x1000

    @classmethod
    def setUpClass(cls):
        source = (MOD / "MenuOpacity/UiPartOpacity.asm").read_text(encoding="utf-8")
        source = source.replace("@VISUAL_POLICY@", hex(POLICY)).replace("@VISUAL_CALLBACK@", hex(cls.callback))
        lines = (line.split(";", 1)[0].strip() for line in source.splitlines())
        asm = "\n".join(line.replace("dword [", "dword ptr [").replace("word [", "word ptr [")
                        for line in lines if line and line != "use64")
        compiled, _ = Ks(KS_ARCH_X86, KS_MODE_64).asm(asm, CODE, as_bytes=True)
        cls.original_entry = CODE + len(compiled)
        cls.code = compiled.ljust(cls.callback - CODE, b"\xcc") + b"\xc3"

    def verify_opacity(self, enabled, returned):
        for address, contents in (
            (POLICY, struct.pack("<I", enabled)),
            (FRAME + 0x10, struct.pack("<Q", ENEMY)), (FRAME + 0x30, struct.pack("<Q", LEADER)),
            (ENEMY + 8, struct.pack("<H", 1)), (STACK + 0x24, b"\xff\0\xca\xfe"),
            (STACK + 0x34, struct.pack("<I", 723)),
        ):
            self.cpu.mem_write(address, contents)
        volatile = (UC_X86_REG_RAX, UC_X86_REG_RCX, UC_X86_REG_RDX, UC_X86_REG_R8, UC_X86_REG_R9,
                    UC_X86_REG_R10, UC_X86_REG_R11, UC_X86_REG_XMM0, UC_X86_REG_XMM1, UC_X86_REG_XMM2,
                    UC_X86_REG_XMM3, UC_X86_REG_XMM4, UC_X86_REG_XMM5)
        registers = {reg: 0xA12345678900 + reg for reg in volatile}
        registers.update({UC_X86_REG_RDI: WORLD, UC_X86_REG_R14: MANAGER, UC_X86_REG_RSP: STACK,
                          UC_X86_REG_RBP: FRAME, UC_X86_REG_EFLAGS: 0x246})
        for register, value in registers.items():
            self.cpu.reg_write(register, value)

        calls = []

        def verify_callback(cpu, address, size, state):
            calls.append(address)
            rsp = cpu.reg_read(UC_X86_REG_RSP)
            self.assertEqual(rsp % 16, 8)
            self.assertEqual(cpu.reg_read(UC_X86_REG_RCX), WORLD + 0xC0)
            self.assertEqual(cpu.reg_read(UC_X86_REG_RDX), MANAGER + 0x10)
            self.assertEqual(cpu.reg_read(UC_X86_REG_R8), LEADER)
            self.assertEqual(cpu.reg_read(UC_X86_REG_R9), (723 << 16) | 255)
            self.assertEqual(cpu.mem_read(rsp + 0x28, 4), b"\x01\0\0\0")
            for register in volatile:
                cpu.reg_write(register, 0x76540 + register)
            cpu.reg_write(UC_X86_REG_EFLAGS, 0x202)
            cpu.reg_write(UC_X86_REG_RAX, returned)

        hook = self.cpu.hook_add(UC_HOOK_CODE, verify_callback, begin=self.callback, end=self.callback)
        self.cpu.emu_start(CODE, self.original_entry, count=100)
        self.cpu.hook_del(hook)
        self.assertEqual(self.cpu.reg_read(UC_X86_REG_RIP), self.original_entry)
        self.assertEqual(calls, [self.callback] if enabled else [])
        self.assertEqual(self.cpu.mem_read(STACK + 0x24, 4), struct.pack("<H", returned if enabled else 255) + b"\xca\xfe")
        for register, value in registers.items():
            self.assertEqual(self.cpu.reg_read(register), value)

    def test_scoped_opacity_changes_the_single_native_word_and_preserves_registers(self):
        self.verify_opacity(1, 128)

    def test_the_percent_zero_can_hide_a_native_sprite(self):
        self.verify_opacity(1, 0)

    def test_suspension_skips_the_managed_callback_and_keeps_stock_opacity(self):
        self.verify_opacity(0, 0)


class GaugeHookTests(FieldHookFixture):
    @classmethod
    def setUpClass(cls):
        cls.assemble("GaugeHook.asm", GAUGE_STORE)

    def verify_hit(self, hit, floor, flags=0x246, neutral=False):
        registers, gauge, saved = self.prepare_hit(hit, flags)
        self.cpu.emu_start(CODE, self.original_entry, count=1024)
        if floor:
            registers[UC_X86_REG_RAX] = hit.damage + 1
        elif neutral:
            registers[UC_X86_REG_RAX] = (hit.gauge + hit.damage) & LOW_WORD
        for register, value in registers.items():
            self.assertEqual(self.cpu.reg_read(register), value)
        self.assertEqual(self.cpu.mem_read(ENEMY + 0x36E0, 4), gauge)
        self.assertEqual(self.cpu.mem_read(FRAME + 0x100, 4), saved)

        if hit.target == ENEMY:
            self.cpu.emu_start(self.original_entry, CODE + len(self.code), count=2)
            after, = struct.unpack("<I", self.cpu.mem_read(ENEMY + 0x36E0, 4))
            expected = 1 if floor else hit.gauge if neutral else (hit.gauge - hit.damage) & LOW_WORD
            self.assertEqual(after, expected)

    def test_signed_gauge_damage_and_saved_damage_boundaries(self):
        values = [-(1 << 31), -1, 0, 1, 2, 8, 9, 20, MAX_I32 - 1, MAX_I32]
        saved_inputs = [-(1 << 31), -1, 0, 1, 150, MAX_I32]
        for gauge, damage, saved in product(values, values, saved_inputs):
            with self.subTest(gauge=gauge, damage=damage, saved=saved):
                floor = 0 < gauge <= damage < MAX_I32 and saved > 0
                self.verify_hit(Hit(gauge=gauge, damage=damage, saved_damage=saved), floor)

    def test_world_and_actor_filters(self):
        cases = [
            Hit(stored=0), Hit(stored=8), Hit(stored=MAX_I32),
            Hit(actor=FOLLOWER), Hit(actor=0), Hit(player=0), Hit(target=0), Hit(target=LEADER),
            Hit(vtable=0), Hit(vtable=ENEMY_TABLE + 8),
            Hit(world=0), Hit(world=8), Hit(world=WORLD + 1), Hit(world=0xFFFFFFFFFFFFFFF8),
            Hit(manager=0), Hit(manager=8), Hit(manager=MANAGER + 1), Hit(manager=0xFFFFFFFFFFFFFFF8),
        ]
        for flags, hit in product([0x202, 0x246, 0xCD6], cases):
            with self.subTest(hit=hit, flags=flags):
                self.verify_hit(hit, False, flags)

    def test_reloads_the_player_for_each_hit_in_the_same_generated_hook(self):
        for flags in [0x202, 0x246, 0xCD6]:
            with self.subTest(flags=flags):
                self.verify_hit(Hit(), True, flags)
                self.verify_hit(Hit(player=FOLLOWER), False, flags)
                self.verify_hit(Hit(actor=FOLLOWER, player=FOLLOWER), True, flags)
                self.verify_hit(Hit(actor=FOLLOWER, manager=0), False, flags)
                self.verify_hit(Hit(actor=FOLLOWER, player=FOLLOWER), True, flags)

    def test_one_hp_mode_keeps_the_companion_targets_gauge_at_its_original_value(self):
        hit = CompanionHit(gauge=9, damage=12, policy=COMPANION_ONE)
        self.verify_hit(hit, False, neutral=True)
        self.verify_hit(replace(hit, policy=0), False)
        self.verify_hit(replace(hit, roster_end=MEMBERS + 8), False)
        self.verify_hit(replace(hit, return_address=FIELD_RETURN + 1), False)
        self.verify_hit(Hit(policy=COMPANION_ONE), True)


class DamageHookTests(FieldHookFixture):
    @classmethod
    def setUpClass(cls):
        cls.assemble("PersonalDamage/DamageHook.asm", DAMAGE_STORE + HP_SUBTRACTION)

    def verify_hit(self, hit, capped, hp=398, flags=0x246):
        registers, gauge, incoming = self.prepare_hit(hit, flags)
        selected = 1 if capped else hit.selected_damage & LOW_WORD
        self.cpu.emu_start(CODE, self.original_entry, count=1024)
        for register, value in registers.items():
            self.assertEqual(self.cpu.reg_read(register), selected if register == UC_X86_REG_RBX else value)
        self.assertEqual(self.cpu.mem_read(ENEMY + 0x36E0, 4), gauge)
        self.assertEqual(self.cpu.mem_read(FRAME + 0x100, 4), incoming)

        # Model the HP getter by supplying EAX before the game's original min and subtraction.
        self.cpu.reg_write(UC_X86_REG_RAX, hp)
        self.cpu.emu_start(self.original_entry, CODE + len(self.code), count=5)
        self.assertEqual(self.cpu.mem_read(FRAME + 0x100, 4), struct.pack("<I", selected))
        self.assertEqual(self.cpu.reg_read(UC_X86_REG_RAX), hp - min(hp, selected))

    def test_only_positive_damage_above_one_is_capped(self):
        values = [-(1 << 31), -1, 0, 1, 2, 195, 398, MAX_I32]
        for selected, incoming, hp in product(values, values, [0, 1, 2, 398]):
            with self.subTest(selected=selected, incoming=incoming, hp=hp):
                self.verify_hit(Hit(saved_damage=incoming, selected_damage=selected), incoming > 0 and selected > 1, hp=hp)

    def test_companions_player_targets_and_unrecognized_targets_keep_original_damage(self):
        cases = [
            Hit(actor=FOLLOWER), Hit(actor=0), Hit(target=0), Hit(target=LEADER), Hit(actor=ENEMY),
            Hit(vtable=0), Hit(vtable=ENEMY_TABLE + 8), Hit(player=0),
            Hit(world=0), Hit(world=8), Hit(world=WORLD + 1), Hit(world=0xFFFFFFFFFFFFFFF8),
            Hit(manager=0), Hit(manager=8), Hit(manager=MANAGER + 1), Hit(manager=0xFFFFFFFFFFFFFFF8),
        ]
        for flags, hit in product([0x202, 0x246, 0xCD6], cases):
            with self.subTest(hit=hit, flags=flags):
                self.verify_hit(hit, False, flags=flags)

    def test_alternating_targets_and_world_changes_do_not_require_reloading_the_hook(self):
        self.verify_hit(Hit(selected_damage=398), True)
        self.verify_hit(Hit(target=SECOND_ENEMY, selected_damage=211), True)
        self.verify_hit(Hit(world=0), False)
        self.verify_hit(Hit(player=FOLLOWER, target=SECOND_ENEMY), False)
        self.verify_hit(Hit(actor=FOLLOWER, player=FOLLOWER, target=SECOND_ENEMY), True)
        self.verify_hit(Hit(actor=FOLLOWER, player=FOLLOWER), True)

    def test_policy_independently_enables_leader_and_companion_damage_limits(self):
        member = CompanionHit(policy=COMPANION_ONE)
        self.verify_hit(member, True)
        self.verify_hit(replace(member, policy=PERSONAL | COMPANION_ONE), True)
        self.verify_hit(replace(member, policy=PERSONAL), False)
        self.verify_hit(replace(member, policy=0), False)
        self.verify_hit(replace(member, return_address=FIELD_RETURN + 1), False)
        self.verify_hit(replace(member, selected_damage=0), False)
        self.verify_hit(member, True, hp=1)
        self.verify_hit(Hit(policy=COMPANION_ONE), False)
        self.verify_hit(Hit(policy=PERSONAL | COMPANION_ONE), True)


@dataclass(frozen=True)
class CompanionHit(Hit):
    actor: int = FOLLOWER
    member_vtable: int = MEMBER_TABLE
    actor_kind: int = 2
    actor_gate: int = 0
    return_address: int = FIELD_RETURN
    roster_start: int = MEMBERS
    roster_end: int = MEMBERS + 16
    roster: tuple[int, ...] = (LEADER, FOLLOWER)
    policy: int = COMPANION_ZERO


class CompanionHookTests(FieldHookFixture):
    @classmethod
    def setUpClass(cls):
        cls.assemble("CompanionDamage/CompanionHook.asm", FIELD_GUARD_BRANCH)

    def setUp(self):
        super().setUp()
        self.fallthrough = self.original_entry + len(FIELD_GUARD_BRANCH)
        self.rejection = self.fallthrough + 0xDEA
        for successor in (self.fallthrough, self.rejection):
            self.cpu.hook_add(UC_HOOK_CODE, lambda cpu, *_: cpu.emu_stop(), begin=successor, end=successor)

    def verify_hit(self, hit, rejected, flags=0x246):
        registers, gauge, saved = self.prepare_hit(hit, flags)
        registers.update({UC_X86_REG_RDX: hit.actor, UC_X86_REG_RCX: hit.target, UC_X86_REG_R10: 0xF123456789ABCDE0})
        for register, value in registers.items():
            self.cpu.reg_write(register, value)

        self.cpu.emu_start(CODE, CODE + 0x2000, count=1024)
        comparison = 1 if rejected else hit.actor_gate
        expected_flags = flags & ~0x8D5
        if comparison == 0:
            expected_flags |= 0x40
        if comparison & 0x80000000:
            expected_flags |= 0x80
        if (comparison & 0xFF).bit_count() % 2 == 0:
            expected_flags |= 0x4
        for register, value in registers.items():
            self.assertEqual(self.cpu.reg_read(register), expected_flags if register == UC_X86_REG_EFLAGS else value)
        self.assertEqual(self.cpu.mem_read(ENEMY + 0x36E0, 4), gauge)
        self.assertEqual(self.cpu.mem_read(FRAME + 0x100, 4), saved)

        self.assertEqual(self.cpu.reg_read(UC_X86_REG_RIP), self.rejection if comparison else self.fallthrough)

    def test_only_the_observed_field_dispatch_rejects_a_roster_member(self):
        self.verify_hit(CompanionHit(), True)
        self.verify_hit(CompanionHit(target=SECOND_ENEMY), True)
        self.verify_hit(CompanionHit(return_address=FIELD_RETURN + 1), False)
        self.verify_hit(CompanionHit(actor_gate=0x80000000), False, flags=0xCD6)
        self.verify_hit(CompanionHit(actor_kind=1), False)
        self.verify_hit(CompanionHit(actor=LEADER), False)
        self.verify_hit(CompanionHit(member_vtable=MEMBER_TABLE + 8), False)
        self.verify_hit(CompanionHit(vtable=ENEMY_TABLE + 8), False)
        self.verify_hit(CompanionHit(target=0), False)
        self.verify_hit(CompanionHit(target=FOLLOWER), False)

    def test_empty_invalid_or_changed_rosters_leave_the_original_comparison_in_effect(self):
        for fields in [
            {"roster_end": MEMBERS}, {"roster_start": 0}, {"roster_start": MEMBERS + 1},
            {"roster_end": MEMBERS + 1}, {"roster_end": MEMBERS + 8 * 65}, {"roster": (LEADER, 0)},
            {"world": 0x800000000000}, {"manager": 0x800000000000}, {"player": 0},
        ]:
            with self.subTest(fields=fields):
                self.verify_hit(replace(CompanionHit(), **fields), False)
        self.verify_hit(CompanionHit(), True)

    def test_one_hp_mode_only_allows_targets_with_a_positive_gauge(self):
        self.verify_hit(CompanionHit(policy=0), False)
        self.verify_hit(CompanionHit(policy=COMPANION_ONE, gauge=1), False)
        self.verify_hit(CompanionHit(policy=COMPANION_ONE, gauge=0), True)
        self.verify_hit(CompanionHit(policy=COMPANION_ONE, gauge=-1), True)

    def test_known_squad_damage_calculation_runs_on_its_own_path(self):
        turn_code = CODE + 0x1000
        self.cpu.mem_write(turn_code, bytes.fromhex("03 51 0C 0F 49 DA"))
        self.cpu.mem_write(ENEMY + 0xC, struct.pack("<I", 394))
        self.cpu.reg_write(UC_X86_REG_RCX, ENEMY)
        self.cpu.reg_write(UC_X86_REG_RDX, -147 & LOW_WORD)
        self.cpu.reg_write(UC_X86_REG_RBX, 0)
        self.cpu.emu_start(turn_code, turn_code + 6, count=2)
        self.assertEqual(247, self.cpu.reg_read(UC_X86_REG_RBX))


if __name__ == "__main__":
    unittest.main(verbosity=2)
