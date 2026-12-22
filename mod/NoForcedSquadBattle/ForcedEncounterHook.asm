use64

@ENCOUNTER_CONTEXT@

cmp bl, 1
jne hit_flag_unverified

; Keep the three original eligibility checks and the enemy's active-action check.
test r15b, r15b
jnz guard_r15
test r14b, r14b
jnz guard_r14
test r12b, r12b
jnz guard_r12
cmp byte [rsp+0x18], 0
jne enemy_action

; The game's category getter already produced R13B. Only an outcome changed here
; needs to recheck the player's live action array.
test r13b, r13b
jnz rejected_by_category
cmp r10d, @BLOCK_FORCED_SQUAD@
jne native_ambush
jmp check_action

rejected_by_category:
cmp r10d, @FORCE_SQUAD_AMBUSH@
jne category_rejected

check_action:
mov r11, @ENCOUNTER_ARRAY_VTABLE@
cmp [rdi+0x2888], r11
jne action_unverified
cmp dword [rdi+0x2890], 0x41
jbe action_unverified
mov r11, [rdi+0x2AA0]
cmp r11, 0x10000
jb action_unverified
cmp r11, rax
jae action_unverified
test r11, 7
jnz action_unverified
mov rax, @ENCOUNTER_ACTION_VTABLE@
cmp [r11], rax
jne action_unverified

cmp r10d, @BLOCK_FORCED_SQUAD@
je suppress
mov r11, @FORCED_COUNTER@
jmp use_encounter_damage

suppress:
mov r11, @REDIRECTED_COUNTER@
mov bl, 0

use_encounter_damage:
; Preserve the native no-HP-charge branch for a hit treated as an ambush.
; The saved frame places the original caller at +0xF0 for logging.
mov rax, [rsp+0xF0]
mov [r11+8], rax
lock inc qword [r11]
pop r11
pop r10
pop rdx
pop rax
popfq
jmp qword [no_field_damage_address]
no_field_damage_address:
dq @NO_FIELD_DAMAGE@

guard_r15:
mov r11, @GUARD_R15_COUNTER@
jmp record_original
guard_r14:
mov r11, @GUARD_R14_COUNTER@
jmp record_original
guard_r12:
mov r11, @GUARD_R12_COUNTER@
jmp record_original
enemy_action:
mov r11, @ENEMY_ACTION_35_COUNTER@
jmp record_original
category_rejected:
mov r11, @CATEGORY_REJECTED_COUNTER@
jmp record_original
native_ambush:
mov r11, @NATIVE_AMBUSH_COUNTER@
jmp record_original
hit_flag_unverified:
mov r11, @HIT_FLAG_UNVERIFIED_COUNTER@
jmp record_original
action_unverified:
mov r11, @ACTION_UNVERIFIED_COUNTER@

record_original:
mov rax, [rsp+0xF0]
mov [r11+8], rax
lock inc qword [r11]
original:
pop r11
pop r10
pop rdx
pop rax
popfq
