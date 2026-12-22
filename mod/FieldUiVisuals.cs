using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Metaphor.FieldCombat.Api;
using Reloaded.Hooks.Definitions;

namespace Metaphor.FieldCombat;

internal sealed class FieldUiVisuals(long imageBase, int imageSize, ReadImage read, Action<string> log,
    Func<IReloadedHooks?>? getHooks = null) : IFieldVisualSettings
{
    private readonly object lifecycle = new();
    private readonly object samples = new();
    private readonly HashSet<int> reported = [];
    private readonly int[] ordinarySamples = new int[(int)VisualScene.Camp + 1];
    private int nativeSamples;
    private readonly List<DrawSlotHook> installed = [];
    private UiRenderBaseline? baseline;
    private HookSession? partHook;
    private ScalePartOpacity? partCallback;
    private nint partPolicy;
    private long sceneRoot;
    private long rootTable;
    private long campTable;
    private int? requestedOpacity;
    private int activeOpacity = 100;
    private bool prepared;
    private bool suspended;
    private bool stopped;
    private long nextSceneSample;
    private int sampledScene;

    private enum VisualScene { Other, Camp }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void DrawPart(nint callable, nint nameReference, nint renderArgument);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ScalePartOpacity(nint atlas, nint animation, nint name, uint opacityAndCell, int partType);

    private sealed record DrawSlotHook(UiDrawSlot Slot, DrawPart Callback, nint Replacement);

    public bool SetMenuOpacity(bool enabled) => SetMenuOpacity(enabled ? IFieldVisualSettings.DefaultMenuOpacity : null);

    public bool SetMenuOpacity(int? percentage)
    {
        if (percentage is < IFieldVisualSettings.MinimumMenuOpacity or > 100)
            return false;
        lock (lifecycle)
        {
            if (stopped || (percentage is < 100 && !EnsurePrepared()))
                return false;
            requestedOpacity = percentage;
            Apply();
            return true;
        }
    }

    private bool EnsurePrepared()
    {
        if (!prepared)
            Prepare();
        return partHook?.State is HookState.Active or HookState.Suspended || installed.Count != 0;
    }

    private void Prepare()
    {
        prepared = true;
        try
        {
            if (XboxUiLayout.Find(imageBase, imageSize, read, log) is not { Root: > 0 } layout)
            {
                log("VISUAL inactive could not verify the Xbox PC field scene root.");
                return;
            }
            baseline = new(imageBase, read, layout, log);
            sceneRoot = imageBase + layout.Root;
            if (getHooks?.Invoke() is { } hooks && baseline.VerifyPartOpacity() && InstallPartHook(hooks))
                return;
            log("VISUAL native sprite hook unavailable. Checking draw callbacks.");
            foreach (var slot in baseline.FindDrawSlots())
                Install(slot);
        }
        catch (Exception error)
        {
            log($"VISUAL renderer preparation ended. {error.Message}");
        }
    }

    private unsafe bool InstallPartHook(IReloadedHooks hooks)
    {
        partPolicy = (nint)NativeMemory.AllocZeroed(sizeof(int));
        partCallback = ScaleNativePart;
        var site = UiRenderBaseline.PartOpacity;
        var program = ReadPartProgram(partPolicy, Marshal.GetFunctionPointerForDelegate(partCallback));
        partHook = new(site, read, log);
        partHook.Install(() => hooks.CreateAsmHook(program, imageBase + site.Rva, new AsmHookOptions
        {
            Behaviour = site.Behaviour,
            PreferRelativeJump = true,
            hookLength = site.Length,
        }));
        return partHook.State == HookState.Active;
    }

    internal static string[] ReadPartProgram(nint policy, nint callback) => Mod.ReadResource(UiRenderBaseline.PartOpacity.Program)
        .Replace("@VISUAL_POLICY@", $"0x{policy:X}", StringComparison.Ordinal)
        .Replace("@VISUAL_CALLBACK@", $"0x{callback:X}", StringComparison.Ordinal)
        .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private int ScaleNativePart(nint atlas, nint animation, nint name, uint opacityAndCell, int partType)
    {
        var original = (ushort)opacityAndCell;
        var percentage = Volatile.Read(ref activeOpacity);
        if (percentage == 100 || original > 255)
            return original;

        try
        {
            if (SceneForLog() != VisualScene.Camp)
                return original;

            Span<byte> atlasBytes = stackalloc byte[UiSpriteRules.MaxName];
            Span<byte> animationBytes = stackalloc byte[UiSpriteRules.MaxName];
            Span<byte> nameBytes = stackalloc byte[UiSpriteRules.MaxName];
            var atlasLength = ReadSymbol(atlas, atlasBytes);
            var animationLength = ReadSymbol(animation, animationBytes);
            var nameLength = ReadSymbol(name, nameBytes);
            if (atlasLength == 0 || animationLength == 0 || nameLength == 0)
                return original;

            var atlasName = atlasBytes[..atlasLength];
            var animationName = animationBytes[..animationLength];
            var partName = nameBytes[..nameLength];
            var part = UiSpriteRules.ClassifyNativePart(atlasName, animationName, partName);
            if (!part.Camp || !IsCamp())
                return original;
            var opacity = UiSpriteRules.NativeOpacity(part, partType, original, percentage);
            ReportNative(atlasName, animationName, partName, partType, (short)(opacityAndCell >> 16), original, opacity);
            return opacity;
        }
        catch (Exception error)
        {
            Volatile.Write(ref activeOpacity, 100);
            log($"VISUAL inactive native sprite inspection failed. {error.Message}");
        }
        return original;
    }

    private static int ReadSymbol(nint address, Span<byte> buffer)
    {
        if (!ReadMemory(address, buffer))
            return 0;
        var length = buffer.IndexOf((byte)0);
        return length > 0 && UiSpriteRules.IsSymbol(buffer[..length]) ? length : 0;
    }

    private void ReportNative(ReadOnlySpan<byte> atlas, ReadOnlySpan<byte> animation,
        ReadOnlySpan<byte> part, int type, short cell, int original, int opacity)
    {
        var key = new HashCode();
        key.AddBytes(atlas);
        key.AddBytes(animation);
        key.AddBytes(part);
        key.Add(type);
        var changed = original != opacity;
        key.Add(changed);
        lock (samples)
        {
            if (nativeSamples >= 72 || !reported.Add(key.ToHashCode()))
                return;
            nativeSamples++;
        }
        log($"VISUAL {(changed ? "native_applied" : "native_observed")} scene=Camp atlas={Encoding.ASCII.GetString(atlas)} " +
            $"animation={Encoding.ASCII.GetString(animation)} part={Encoding.ASCII.GetString(part)} cell={cell} " +
            $"type={type} alpha={original}->{opacity}");
    }

    private void Install(UiDrawSlot slot)
    {
        var entry = checked((int)(slot.Original - imageBase));
        Span<byte> actual = stackalloc byte[slot.OriginalCode.Length];
        if (!read(entry, actual) || !actual.SequenceEqual(slot.OriginalCode))
        {
            log($"VISUAL original draw instructions changed at +0x{entry:X}");
            return;
        }
        var original = Marshal.GetDelegateForFunctionPointer<DrawPart>((nint)slot.Original);
        var campOwner = slot.Type.Contains("@camp@layout@ui@app@", StringComparison.Ordinal);
        DrawPart callback = (callable, name, argument) => Draw(original, callable, name, argument, campOwner);
        var replacement = Marshal.GetFunctionPointerForDelegate(callback);
        if (ReplaceSlot(slot.Rva, (nint)slot.Original, replacement))
        {
            installed.Add(new(slot, callback, replacement));
            log($"VISUAL callback_ready slot=+0x{slot.Rva:X} draw=+0x{entry:X} type={slot.Type}");
        }
        else
            log($"VISUAL callback_unavailable slot=+0x{slot.Rva:X}");
    }

    private unsafe void Draw(DrawPart original, nint callable, nint nameReference, nint argument, bool campOwner)
    {
        var percentage = Volatile.Read(ref activeOpacity);
        if (percentage == 100)
        {
            original(callable, nameReference, argument);
            return;
        }

        Span<byte> copy = stackalloc byte[UiSpriteRules.ArgumentSize];
        var changed = false;
        try
        {
            GetCurrentThreadStackLimits(out var low, out var high);
            Span<byte> name = stackalloc byte[UiSpriteRules.MaxName];
            var length = 0;
            if (OnStack(nameReference, sizeof(long), low, high) && ReadMemory(Pointer(nameReference), name))
                length = name.IndexOf((byte)0);
            if (length > 0 && UiSpriteRules.IsSymbol(name[..length]))
            {
                var part = UiSpriteRules.Classify(name[..length], campOwner);
                var percent = part.Camp && !part.Mask && IsCamp() ? percentage : 100;
                string? rejected = null;
                if (percent != 100)
                {
                    // Forward a temporary copy only when the caller supplied frame-local data.
                    if (!OnStack(argument, copy.Length, low, high))
                        rejected = "argument_outside_stack";
                    else if (!ReadMemory(argument, copy))
                        rejected = "argument_unreadable";
                    else if (!(changed = UiSpriteRules.TryScaleAlpha(copy, percent)))
                        rejected = "argument_layout";
                }
                Report(name[..length], part, percent, changed, rejected);
            }
            else
                ReportUnreadableName();
        }
        catch (Exception error)
        {
            changed = false;
            Volatile.Write(ref activeOpacity, 100);
            log($"VISUAL inactive draw inspection failed. {error.Message}");
        }

        fixed (byte* replacement = copy)
            original(callable, nameReference, changed ? (nint)replacement : argument);
    }

    private void Report(ReadOnlySpan<byte> name, UiSpriteRules.Part part, int percent, bool changed, string? rejected)
    {
        var scene = SceneForLog();
        ref var ordinary = ref ordinarySamples[(int)scene];
        var sample = percent == 100 && !part.Camp;
        if (sample && Volatile.Read(ref ordinary) >= 24)
            return;
        var key = new HashCode();
        key.AddBytes(name);
        key.Add(scene);
        key.Add(percent);
        key.Add(rejected);
        lock (samples)
        {
            if (reported.Count >= 200 || (sample && ordinary >= 24) || !reported.Add(key.ToHashCode()))
                return;
            if (sample)
                Volatile.Write(ref ordinary, ordinary + 1);
        }
        var symbol = Encoding.ASCII.GetString(name);
        var action = changed ? "applied" : percent < 100 ? "argument_unverified" : "observed";
        log($"VISUAL {action} scene={scene} part={symbol} camp_part={part.Camp} opacity={percent}" +
            (rejected is null ? "" : $" reason={rejected}"));
    }

    // Sample the scene for logging only. Applying a visual rule always rechecks the current scene.
    private VisualScene SceneForLog()
    {
        var now = Environment.TickCount64;
        var next = Volatile.Read(ref nextSceneSample);
        if (now >= next && Interlocked.CompareExchange(ref nextSceneSample, now + 100, next) == next)
        {
            var scene = IsCamp() ? VisualScene.Camp : VisualScene.Other;
            Volatile.Write(ref sampledScene, (int)scene);
        }
        return (VisualScene)Volatile.Read(ref sampledScene);
    }

    private int unreadableName;

    private void ReportUnreadableName()
    {
        if (Interlocked.Exchange(ref unreadableName, 1) == 0)
            log("VISUAL observed a draw callback with no verified part name");
    }

    private bool IsCamp()
    {
        var root = Pointer(sceneRoot);
        if (!HasType(Pointer(root), ".?AVfldScene_Root@fld@app@@\0"u8, ref rootTable))
            return false;
        var machine = Pointer(root + 0x10);
        var scene = Pointer(machine + 0x10);
        var table = Pointer(scene);
        return HasType(table, ".?AVfldScene_Camp@fld@app@@\0"u8, ref campTable) &&
            Pointer(table + 0x18) == imageBase + XboxUiLayout.CampUpdate;
    }

    private bool HasType(long table, ReadOnlySpan<byte> expected, ref long cached)
    {
        if (table != 0 && table == Volatile.Read(ref cached))
            return true;
        if (baseline is null || !baseline.IsData(table - imageBase - 8, 16))
            return false;
        var locator = Pointer(table - 8) - imageBase;
        Span<byte> descriptor = stackalloc byte[24];
        if (!baseline.IsData(locator, descriptor.Length) || !read((int)locator, descriptor) ||
            BinaryPrimitives.ReadInt32LittleEndian(descriptor) != 1 ||
            BinaryPrimitives.ReadInt32LittleEndian(descriptor[4..]) != 0 ||
            BinaryPrimitives.ReadInt32LittleEndian(descriptor[20..]) != locator)
            return false;
        var nameRva = (long)BinaryPrimitives.ReadUInt32LittleEndian(descriptor[12..]) + 16;
        Span<byte> name = stackalloc byte[expected.Length];
        if (!baseline.IsData(nameRva, name.Length) || !read((int)nameRva, name) || !name.SequenceEqual(expected))
            return false;
        Volatile.Write(ref cached, table);
        return true;
    }

    private static long Pointer(long address)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        return ReadMemory(address, bytes) ? BinaryPrimitives.ReadInt64LittleEndian(bytes) : 0;
    }

    private static bool OnStack(nint address, int size, nuint low, nuint high) =>
        high >= (nuint)size && (nuint)address >= low && (nuint)address <= high - (nuint)size;

    private unsafe void Apply()
    {
        var opacity = stopped || suspended ? 100 : requestedOpacity ?? 100;
        Volatile.Write(ref activeOpacity, opacity);
        if (partPolicy != 0)
            Volatile.Write(ref *(int*)partPolicy, opacity != 100 && partHook?.State == HookState.Active ? 1 : 0);
    }

    internal void Suspend()
    {
        lock (lifecycle)
        {
            suspended = true;
            Apply();
            partHook?.Suspend();
        }
    }

    internal void Resume()
    {
        lock (lifecycle)
        {
            if (stopped)
                return;
            var recheckingNative = partHook?.State == HookState.Suspended;
            partHook?.Resume();
            suspended = (recheckingNative && partHook?.State != HookState.Active) ||
                installed.Any(hook => Pointer(imageBase + hook.Slot.Rva) != hook.Replacement);
            if (suspended)
                log("VISUAL inactive an installed draw callback changed. Restart the game.");
            Apply();
        }
    }

    internal void Stop()
    {
        lock (lifecycle)
        {
            if (stopped)
                return;
            stopped = true;
            Apply();
            partHook?.Stop();
            foreach (var hook in installed)
                ReplaceSlot(hook.Slot.Rva, hook.Replacement, (nint)hook.Slot.Original);
        }
    }

    private unsafe bool ReplaceSlot(int rva, nint expected, nint replacement)
    {
        var address = (nint)(imageBase + rva);
        if (Pointer(address) != expected || !VirtualProtect(address, 8, 0x04, out var originalProtection))
            return false;
        try
        {
            return Interlocked.CompareExchange(ref *(nint*)address, replacement, expected) == expected;
        }
        finally
        {
            if (!VirtualProtect(address, 8, originalProtection, out _))
                log($"VISUAL could not restore the page protection at +0x{rva:X}");
        }
    }

    private static unsafe bool ReadMemory(long address, Span<byte> bytes)
    {
        if (address < 0x10000 || address > 0x800000000000 - bytes.Length)
            return false;
        fixed (byte* destination = bytes)
            return ReadProcessMemory(-1, (nint)address, destination, (nuint)bytes.Length, out var copied) &&
                copied == (nuint)bytes.Length;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void GetCurrentThreadStackLimits(out nuint low, out nuint high);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualProtect(nint address, nuint length, uint protection, out uint previous);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool ReadProcessMemory(nint process, nint address, byte* buffer, nuint size, out nuint read);
}
