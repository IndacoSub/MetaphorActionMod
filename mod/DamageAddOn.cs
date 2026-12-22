using System.Text.Json;
using Metaphor.FieldCombat.Api;
using Reloaded.Mod.Interfaces;
using Reloaded.Mod.Interfaces.Internal;

namespace Metaphor.FieldCombat;

public sealed class Mod : IMod
{
#if COMPANION_DAMAGE
    private const string Name = "Metaphor Action Mod - Companion Damage";
    private const string Id = "indacosub.metaphor.fieldcombat.companiondamage";
    private string? configPath;
#elif NO_FORCED_SQUAD_BATTLE
    private const string Name = "Metaphor Action Mod - Squad Battle Ambushes";
    private const string Id = "indacosub.metaphor.fieldcombat.noforcedsquadbattle";
    private string? configPath;
#else
    private const string Name = "Metaphor Action Mod - Personal Damage";
#endif
    private readonly object lifecycle = new();
    private IFieldCombatSettings? settings;
    private ILoggerV1? logger;
    private bool closed;

    public void StartEx(IModLoaderV1 loader, IModConfigV1 modConfig)
    {
        lock (lifecycle)
        {
            if (closed || settings is not null)
                return;
            logger = loader.GetLogger();
            if (loader.GetController<IFieldCombatSettings>()?.TryGetTarget(out settings) != true || settings is null)
            {
                Log("Inactive: the Metaphor Action Mod controller is unavailable.");
                return;
            }
#if COMPANION_DAMAGE || NO_FORCED_SQUAD_BATTLE
            if (loader is not IModLoaderV3 configuredLoader)
            {
                settings = null;
                Log("Inactive: Reloaded II could not provide the user config directory.");
                return;
            }
            configPath = Path.Combine(configuredLoader.GetModConfigDirectory(Id), "Config.json");
#endif
            Apply(true);
        }
    }

    private void Apply(bool enabled)
    {
        if (settings is null)
            return;
#if COMPANION_DAMAGE
        int? limit = null;
        if (enabled)
        {
            try
            {
                limit = LoadLimit(configPath!);
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                settings.SetCompanionDamage(null);
                Log($"Inactive: invalid companion damage config. {error.Message}");
                return;
            }
        }
        var accepted = settings.SetCompanionDamage(limit);
        if (enabled && !accepted)
            Log("Inactive: the required field hooks could not be verified.");
        else if (limit is not null)
            Log($"Active: companion field damage capped at {limit} HP with stun prevention.");
#elif NO_FORCED_SQUAD_BATTLE
        var mode = SquadBattleAmbush.Default;
        if (enabled)
        {
            try
            {
                mode = LoadAmbushMode(configPath!);
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                settings.SetSquadBattleAmbush(SquadBattleAmbush.Default);
                Log($"Inactive: invalid Squad Battle ambush config. {error.Message}");
                return;
            }
        }
        var accepted = settings.SetSquadBattleAmbush(mode);
        if (enabled && !accepted)
            Log("Inactive: the field damage encounter branch could not be verified.");
        else if (enabled)
            Log($"Squad Battle ambush mode: {mode}.");
#else
        var accepted = settings.SetPersonalDamage(enabled);
        if (enabled && !accepted)
            Log("Inactive: the required field hooks could not be verified.");
        else if (enabled)
            Log("Active: current player's eligible field hits capped at 1 HP.");
#endif
    }

#if COMPANION_DAMAGE
    internal static int LoadLimit(string path)
    {
        if (!File.Exists(path))
            return 0;
        using var config = JsonDocument.Parse(File.ReadAllText(path));
        if (config.RootElement.ValueKind == JsonValueKind.Object)
        {
            if (!config.RootElement.TryGetProperty("MaximumHp", out var value))
                return 0;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var maximumHp) && maximumHp is 0 or 1)
                return maximumHp;
        }
        throw new JsonException("MaximumHp must be 0 or 1.");
    }
#elif NO_FORCED_SQUAD_BATTLE
    internal static SquadBattleAmbush LoadAmbushMode(string path)
    {
        if (!File.Exists(path))
            return SquadBattleAmbush.Never;
        using var config = JsonDocument.Parse(File.ReadAllText(path));
        if (config.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("Ambush config must be an object.");
        if (!config.RootElement.TryGetProperty("AmbushMode", out var value))
            return SquadBattleAmbush.Never;
        return (value.ValueKind == JsonValueKind.String ? value.GetString() : null) switch
        {
            nameof(SquadBattleAmbush.Default) => SquadBattleAmbush.Default,
            nameof(SquadBattleAmbush.Never) => SquadBattleAmbush.Never,
            nameof(SquadBattleAmbush.Always) => SquadBattleAmbush.Always,
            _ => throw new JsonException("AmbushMode must be Default, Never or Always."),
        };
    }
#endif

    private void Log(string message)
    {
        var version = typeof(Mod).Assembly.GetName().Version!.ToString(3);
        var line = $"[{Name} {version}] {message}";
        if (logger is ILogger reloadedLogger)
            reloadedLogger.WriteLine(line);
        else
            Console.WriteLine(line);
    }

    public bool CanSuspend() => true;
    public bool CanUnload() => false;
    public Action Disposing => Unload;

    public void Suspend()
    {
        lock (lifecycle)
            Apply(false);
    }

    public void Resume()
    {
        lock (lifecycle)
            if (!closed)
                Apply(true);
    }

    public void Unload()
    {
        lock (lifecycle)
        {
            closed = true;
            Apply(false);
            settings = null;
        }
    }
}
