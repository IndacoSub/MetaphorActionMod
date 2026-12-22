using System.Text.Json;
using Metaphor.FieldCombat.Api;
using Reloaded.Mod.Interfaces;
using Reloaded.Mod.Interfaces.Internal;

namespace Metaphor.FieldCombat;

public sealed class Mod : IMod
{
    private const string Name = "Metaphor Action Mod - Menu Opacity";
    private const string Id = "indacosub.metaphor.fieldcombat.menuopacity";
    private string? configPath;
    private readonly object lifecycle = new();
    private IFieldVisualSettings? settings;
    private ILoggerV1? logger;
    private bool closed;

    public void StartEx(IModLoaderV1 loader, IModConfigV1 config)
    {
        lock (lifecycle)
        {
            if (closed || settings is not null)
                return;
            logger = loader.GetLogger();
            if (loader.GetController<IFieldVisualSettings>()?.TryGetTarget(out settings) != true || settings is null)
            {
                Log("Inactive: the Metaphor Action Mod visual controller is unavailable.");
                return;
            }
            if (loader is not IModLoaderV3 configuredLoader)
            {
                settings = null;
                Log("Inactive: Reloaded II could not provide the user config directory.");
                return;
            }
            configPath = Path.Combine(configuredLoader.GetModConfigDirectory(Id), "Config.json");
            Apply(true);
        }
    }

    private void Apply(bool enabled)
    {
        if (settings is null)
            return;
        int? percentage = null;
        if (enabled)
        {
            try
            {
                percentage = LoadOpacity(configPath!);
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                settings.SetMenuOpacity(null);
                Log($"Inactive: invalid menu opacity config. {error.Message}");
                return;
            }
        }
        var accepted = settings.SetMenuOpacity(percentage);
        if (enabled)
            Log(accepted ? $"Ready: opacity configured at {percentage}%. See VISUAL native_applied for modified draws." :
                "Inactive: the required Xbox PC draw path could not be verified.");
    }

    internal static int LoadOpacity(string path)
    {
        if (!File.Exists(path))
            return IFieldVisualSettings.DefaultMenuOpacity;
        using var config = JsonDocument.Parse(File.ReadAllText(path));
        if (config.RootElement.ValueKind == JsonValueKind.Object)
        {
            if (!config.RootElement.TryGetProperty("OpacityPercent", out var value))
                return IFieldVisualSettings.DefaultMenuOpacity;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var percentage) && percentage is >= 0 and <= 100)
                return Math.Max(percentage, IFieldVisualSettings.MinimumMenuOpacity);
        }
        throw new JsonException($"OpacityPercent must be an integer from {IFieldVisualSettings.MinimumMenuOpacity} to 100. " +
            "Legacy settings below the minimum are read at the minimum.");
    }

    private void Log(string message)
    {
        var version = typeof(Mod).Assembly.GetName().Version!.ToString(3);
        var line = $"[{Name} {version}] {message}";
        if (logger is ILogger sink)
            sink.WriteLine(line);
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
