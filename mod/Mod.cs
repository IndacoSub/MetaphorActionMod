using System.Diagnostics;
using System.Runtime.InteropServices;
using Metaphor.FieldCombat.Api;
using Reloaded.Hooks.Definitions;
using Reloaded.Mod.Interfaces;
using Reloaded.Mod.Interfaces.Internal;

namespace Metaphor.FieldCombat;

[Flags]
internal enum DamagePolicy
{
    None = 0, Personal = 1, CompanionZero = 2, CompanionOne = 4,
    BlockForcedSquadBattle = 8, ForceSquadBattleAmbush = 16,
}

public sealed class Mod : IMod, IExports, IFieldCombatSettings
{
    private const string Name = "Metaphor Action Mod";
    private const int EncounterCounterSize = 2 * sizeof(long);
    private static readonly string[] EncounterCountNames =
    [
        "redirected", "forced", "field_rule", "leader_action_41", "guard_r15", "guard_r14", "guard_r12",
        "enemy_action_35", "category_rejected", "native_ambush", "action_unverified", "leader_unverified",
        "world_unverified", "field_transition", "enemy_roster_unverified", "attacker_unregistered", "hit_flag_unverified",
    ];
    private readonly object lifecycle = new();
    private readonly List<HookSession> sessions = [];
    private HookSession? gauge;
    private HookSession? damage;
    private HookSession? guard;
    private HookSession? encounter;
    private Func<HookSession?>? installEncounter;
    private Timer? encounterLogTimer;
    private readonly long[] encountersLogged = new long[EncounterCountNames.Length];
    private FieldUiVisuals? visuals;
    private nint policyAddress;
    private int? companionLimit;
    private bool personalEnabled;
    private SquadBattleAmbush ambushMode;
    private bool suspended;
    private bool started;
    private bool closed;

    public void StartEx(IModLoaderV1 loaderApi, IModConfigV1 modConfig)
    {
        lock (lifecycle)
        {
            if (started || closed)
                return;
            started = true;
            Start(loaderApi);
        }
    }

    private void Start(IModLoaderV1 loaderApi)
    {
        ILogger? logger = null;
        var version = typeof(Mod).Assembly.GetName().Version!.ToString(3);
        void Log(string message)
        {
            var line = $"[{Name} {version}] {message}";
            if (logger is not null)
            {
                try
                {
                    logger.WriteLine(line);
                    return;
                }
                catch (Exception)
                {
                    // A closed loader can lose its log sink while it is disposing the mod.
                }
            }
            try { Console.WriteLine(line); }
            catch (Exception error) when (error is IOException or ObjectDisposedException) { }
        }
        try
        {
            if (loaderApi is not IModLoader loader)
            {
                Log("Inactive: this Reloaded II version does not expose the required mod API.");
                return;
            }
            logger = loader.GetLogger() as ILogger;
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            {
                Log("Inactive: Windows x64 is required.");
                return;
            }

            using var process = Process.GetCurrentProcess();
            using var module = process.MainModule;
            if (module is null || !string.Equals(module.ModuleName, "METAPHOR.exe", StringComparison.OrdinalIgnoreCase))
            {
                Log("Inactive: the main module is not METAPHOR.exe.");
                return;
            }

            var moduleBase = module.BaseAddress.ToInt64();
            var imageSize = module.ModuleMemorySize;
            var processHandle = GetCurrentProcess();
            bool Read(int rva, Span<byte> bytes) => ReadLoadedImage(processHandle, moduleBase, imageSize, rva, bytes);
            IReloadedHooks? GetHooks() => loader.GetController<IReloadedHooks>()?.TryGetTarget(out var available) == true
                ? available : null;
            Log($"Loaded image size 0x{imageSize:X}.");
            visuals = new(moduleBase, imageSize, Read, Log, GetHooks);
            loader.AddOrReplaceController<IFieldVisualSettings>(this, visuals);
            if (!Baseline.TryResolve(Baseline.Gauge, imageSize, moduleBase, Read, Log, out var worldSlot))
                return;

            if (GetHooks() is not { } hooks)
            {
                Log("Inactive: the Reloaded Universal Shared Hooks controller is unavailable.");
                return;
            }

            policyAddress = AllocatePolicy();
            HookSession Install(HookSite site)
            {
                var assembly = ReadHookProgram(site, worldSlot, moduleBase, policyAddress.ToInt64());
                var session = new HookSession(site, Read, Log);
                sessions.Add(session);
                session.Install(() => hooks.CreateAsmHook(assembly, moduleBase + site.Rva, new AsmHookOptions
                {
                    Behaviour = site.Behaviour,
                    PreferRelativeJump = true,
                    hookLength = site.Length,
                }));
                return session;
            }

            gauge = Install(Baseline.Gauge);
            if (gauge.State != HookState.Active)
                return;
            damage = Install(Baseline.PersonalDamage);
            if (Baseline.TryResolve(Baseline.CompanionDamage, imageSize, moduleBase, Read, Log, out var companionWorld) && companionWorld == worldSlot)
                guard = Install(Baseline.CompanionDamage);
            installEncounter = () =>
            {
                if (!Baseline.VerifyForcedEncounter(moduleBase, imageSize, worldSlot, Read, Log))
                    return null;
                var session = Install(Baseline.ForcedEncounter);
                if (session.State == HookState.Active)
                {
                    Install(Baseline.EncounterPrecheck);
                    encounterLogTimer = new(_ => LogEncounterCounts(moduleBase, imageSize, Log), null, 1000, 1000);
                }
                return session;
            };
            loader.AddOrReplaceController<IFieldCombatSettings>(this, this);
        }
        catch (Exception error)
        {
            Log($"Startup error: {error.Message}");
            Unload();
        }
    }

    internal static string[] ReadHookProgram(HookSite site, long worldSlot, long moduleBase, long policyAddress)
    {
        var guardSite = site == Baseline.CompanionDamage;
        var encounterSite = site == Baseline.ForcedEncounter || site == Baseline.EncounterPrecheck;
        var program = ReadResource(site.Program);
        if (encounterSite)
            program = program.Replace("@ENCOUNTER_CONTEXT@", ReadResource("EncounterContext.asm"), StringComparison.Ordinal);
        program = program
            .Replace("@LEADER_HIT@", ReadResource("LeaderHit.asm"), StringComparison.Ordinal)
            .Replace("@MEMBER_HIT@", ReadResource("MemberHit.asm"), StringComparison.Ordinal)
            .Replace("@MEMBER_MISS@", guardSite ? "original" : "leader", StringComparison.Ordinal)
            .Replace("@ATTACKER@", guardSite ? "rdx" : "r14", StringComparison.Ordinal)
            .Replace("@RETURN_STACK_OFFSET@", guardSite ? "0x200" : "0x208", StringComparison.Ordinal)
            .Replace("@FIELD_RETURN@", $"0x{moduleBase + Baseline.FieldDispatchReturnRva:X}", StringComparison.Ordinal)
            .Replace("@FIELD_WORLD@", $"0x{worldSlot:X}", StringComparison.Ordinal)
            .Replace("@ENEMY_VTABLE@", $"0x{moduleBase + Baseline.EnemyVtableRva:X}", StringComparison.Ordinal)
            .Replace("@MEMBER_VTABLE@", $"0x{moduleBase + Baseline.MemberVtableRva:X}", StringComparison.Ordinal)
            .Replace("@PLAYER_VTABLE@", $"0x{moduleBase + XboxUiLayout.PlayerVtable:X}", StringComparison.Ordinal)
            .Replace("@ENCOUNTER_ARRAY_VTABLE@", $"0x{moduleBase + Baseline.EncounterArrayVtableRva:X}", StringComparison.Ordinal)
            .Replace("@ENCOUNTER_ACTION_VTABLE@", $"0x{moduleBase + Baseline.EncounterActionVtableRva:X}", StringComparison.Ordinal)
            .Replace("@NO_FIELD_DAMAGE@", $"0x{moduleBase + Baseline.PlayerNoFieldDamageRva:X}", StringComparison.Ordinal)
            .Replace("@POLICY@", $"0x{policyAddress:X}", StringComparison.Ordinal)
            .Replace("@PERSONAL@", $"0x{(int)DamagePolicy.Personal:X}", StringComparison.Ordinal)
            .Replace("@COMPANION_ZERO@", $"0x{(int)DamagePolicy.CompanionZero:X}", StringComparison.Ordinal)
            .Replace("@COMPANION_ONE@", $"0x{(int)DamagePolicy.CompanionOne:X}", StringComparison.Ordinal)
            .Replace("@COMPANION_ENABLED@", $"0x{(int)(DamagePolicy.CompanionZero | DamagePolicy.CompanionOne):X}", StringComparison.Ordinal)
            .Replace("@BLOCK_FORCED_SQUAD@", $"0x{(int)DamagePolicy.BlockForcedSquadBattle:X}", StringComparison.Ordinal)
            .Replace("@FORCE_SQUAD_AMBUSH@", $"0x{(int)DamagePolicy.ForceSquadBattleAmbush:X}", StringComparison.Ordinal)
            .Replace("@AMBUSH_MODE_MASK@", $"0x{(int)(DamagePolicy.BlockForcedSquadBattle | DamagePolicy.ForceSquadBattleAmbush):X}", StringComparison.Ordinal);
        if (encounterSite)
        {
            for (var index = 0; index < EncounterCountNames.Length; index++)
            {
                var name = EncounterCountNames[index].ToUpperInvariant();
                var address = policyAddress + sizeof(long) + index * EncounterCounterSize;
                program = program.Replace($"@{name}_COUNTER@", $"0x{address:X}", StringComparison.Ordinal);
            }
        }
        return program.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    internal static string ReadResource(string name)
    {
        using var resource = typeof(Mod).Assembly.GetManifestResourceStream($"Metaphor.FieldCombat.{name}")
            ?? throw new InvalidOperationException($"The mod DLL is missing {name}.");
        using var reader = new StreamReader(resource);
        return reader.ReadToEnd();
    }

    private static unsafe bool ReadLoadedImage(nint process, long moduleBase, int imageSize, int rva, Span<byte> bytes)
    {
        if (rva < 0 || rva > imageSize - bytes.Length)
            return false;
        fixed (byte* destination = bytes)
        {
            return ReadProcessMemory(process, (nint)(moduleBase + rva), destination, (nuint)bytes.Length, out var copied) &&
                copied == (nuint)bytes.Length;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool ReadProcessMemory(nint process, nint address, byte* buffer, nuint count, out nuint copied);

    // Keep the policy word, counts and their most recent callers readable for the process lifetime.
    private static unsafe nint AllocatePolicy() =>
        (nint)NativeMemory.AllocZeroed((nuint)(sizeof(long) + EncounterCountNames.Length * EncounterCounterSize));

    private unsafe void LogEncounterCounts(long imageBase, int imageSize, Action<string> log)
    {
        var counters = (byte*)policyAddress + sizeof(long);
        for (var index = 0; index < EncounterCountNames.Length; index++)
        {
            var counter = (long*)(counters + index * EncounterCounterSize);
            var total = Volatile.Read(ref counter[0]);
            ref var logged = ref encountersLogged[index];
            var previous = Volatile.Read(ref logged);
            if (total > previous && Interlocked.CompareExchange(ref logged, total, previous) == previous)
            {
                var callerRva = Volatile.Read(ref counter[1]) - imageBase;
                var caller = callerRva >= 0 && callerRva < imageSize ? $"+0x{callerRva:X}" : "outside_image";
                log($"ENCOUNTER {EncounterCountNames[index]}={total} native_action=0x41 last_caller={caller}");
            }
        }
    }

    private static bool CanConfigure(HookSession? session) => session?.State is HookState.Active or HookState.Suspended;

    public bool SetPersonalDamage(bool enabled)
    {
        lock (lifecycle)
        {
            if (closed)
                return false;
            personalEnabled = enabled && CanConfigure(damage);
            WritePolicy();
            return !enabled || personalEnabled;
        }
    }

    public bool SetCompanionDamage(int? maximumHp)
    {
        lock (lifecycle)
        {
            if (closed)
                return false;
            var available = CanConfigure(guard) && (maximumHp == 0 ||
                maximumHp == 1 && CanConfigure(gauge) && CanConfigure(damage));
            companionLimit = available ? maximumHp : null;
            WritePolicy();
            return maximumHp is null || companionLimit == maximumHp;
        }
    }

    public bool SetForcedSquadBattlesBlocked(bool enabled) =>
        SetSquadBattleAmbush(enabled ? SquadBattleAmbush.Never : SquadBattleAmbush.Default);

    public bool SetSquadBattleAmbush(SquadBattleAmbush mode)
    {
        lock (lifecycle)
        {
            if (closed || !Enum.IsDefined(mode))
                return false;
            if (mode != SquadBattleAmbush.Default && installEncounter is { } install)
            {
                installEncounter = null;
                encounter = install();
            }
            ambushMode = CanConfigure(encounter) ? mode : SquadBattleAmbush.Default;
            WritePolicy();
            return ambushMode == mode;
        }
    }

    private unsafe void WritePolicy()
    {
        if (policyAddress == 0)
            return;
        var policy = closed || suspended ? DamagePolicy.None : SelectPolicy(personalEnabled, companionLimit,
            gauge?.State == HookState.Active, damage?.State == HookState.Active, guard?.State == HookState.Active,
            ambushMode, encounter?.State == HookState.Active);
        Volatile.Write(ref *(int*)policyAddress, (int)policy);
    }

    internal static DamagePolicy SelectPolicy(bool personal, int? companion, bool gaugeActive, bool damageActive, bool guardActive,
        SquadBattleAmbush ambushMode = SquadBattleAmbush.Default, bool encounterActive = false)
    {
        var policy = personal && damageActive ? DamagePolicy.Personal : DamagePolicy.None;
        if (encounterActive)
            policy |= ambushMode switch
            {
                SquadBattleAmbush.Never => DamagePolicy.BlockForcedSquadBattle,
                SquadBattleAmbush.Always => DamagePolicy.ForceSquadBattleAmbush,
                _ => DamagePolicy.None,
            };
        if (guardActive)
        {
            if (companion == 0)
                policy |= DamagePolicy.CompanionZero;
            else if (companion == 1 && gaugeActive && damageActive)
                policy |= DamagePolicy.CompanionOne;
        }
        return policy;
    }

    public Type[] GetTypes() => [typeof(IFieldCombatSettings), typeof(IFieldVisualSettings)];

    public bool CanSuspend() => true;
    public bool CanUnload() => false;
    public void Suspend()
    {
        lock (lifecycle)
        {
            suspended = true;
            WritePolicy();
            visuals?.Suspend();
            foreach (var session in sessions)
                session.Suspend();
        }
    }

    public void Resume()
    {
        lock (lifecycle)
        {
            if (closed)
                return;
            foreach (var session in sessions)
                session.Resume();
            suspended = false;
            WritePolicy();
            visuals?.Resume();
        }
    }

    public void Unload()
    {
        lock (lifecycle)
        {
            closed = true;
            WritePolicy();
            encounterLogTimer?.Dispose();
            visuals?.Stop();
            foreach (var session in sessions)
                session.Stop();
        }
    }

    public Action Disposing => Unload;
}
