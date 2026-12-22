using Reloaded.Hooks.Definitions;

namespace Metaphor.FieldCombat;

internal enum HookState { New, Active, Suspended, Stopped, Faulted }

// Mod serializes all access to a session, including Reloaded's Suspend and Disposing calls.
internal sealed class HookSession(HookSite site, ReadImage read, Action<string> log)
{
    private IAsmHook? hook;
    private byte[]? installedWindow;

    internal HookState State { get; private set; }

    internal void Install(Func<IAsmHook> prepare)
    {
        if (State != HookState.New)
            return;
        State = HookState.Stopped;
        try
        {
            if (!site.HasOriginal(read))
            {
                log($"Inactive: the instructions at +0x{site.Rva:X} changed after baseline verification or could not be read.");
                return;
            }

            var prepared = prepare();
            if (!site.HasOriginal(read))
            {
                log($"Inactive: the instructions at +0x{site.Rva:X} changed during preparation or could not be read.");
                return;
            }

            hook = prepared ?? throw new InvalidOperationException("The hook provider returned no prepared hook.");
            hook = hook.Activate() ?? throw new InvalidOperationException("The hook provider returned no activated hook.");
            var window = new byte[site.Original.Length];
            if (!read(site.Rva, window) || !site.MatchesRelativeJump(window))
                throw new InvalidOperationException("Could not verify the installed jump and its following instructions.");

            installedWindow = window;
            // Some Reloaded versions leave IsEnabled unset after Activate. Verify the entry above and
            // rely on IsEnabled only after an explicit Enable or Disable request.
            State = HookState.Active;
            log($"Active: {site.Effect}");
        }
        catch (Exception error)
        {
            RollBack($"Activation failed: {error.Message}");
        }
    }

    internal void Suspend()
    {
        if (State != HookState.Active || !Disable())
            return;

        try
        {
            if (MatchesInstalledWindow())
            {
                State = HookState.Suspended;
                log("Suspended: this mod's field hook is paused.");
                return;
            }
        }
        catch (Exception error)
        {
            log($"Could not recheck the suspended hook: {error.Message}");
        }

        State = HookState.Stopped;
        log("Inactive: our hook was suspended and the field instructions could not be verified. Restart the game before enabling it again.");
    }

    internal void Resume()
    {
        if (State != HookState.Suspended)
            return;
        try
        {
            if (!MatchesInstalledWindow())
            {
                State = HookState.Stopped;
                log("Inactive: the installed field instructions changed or could not be read. Restart the game before enabling the mod again.");
                return;
            }

            hook!.Enable();
            if (!hook.IsEnabled)
                throw new InvalidOperationException("The hook provider did not confirm reactivation.");
            State = HookState.Active;
            log($"Active: {site.Effect}");
        }
        catch (Exception error)
        {
            RollBack($"Reactivation failed: {error.Message}");
        }
    }

    internal void Stop()
    {
        if ((State is HookState.Active or HookState.Faulted) && !Disable())
            return;
        State = HookState.Stopped;
    }

    private void RollBack(string reason)
    {
        if (hook is null)
        {
            log($"Inactive: {reason}");
            return;
        }
        log(reason);
        if (Disable())
        {
            State = HookState.Stopped;
            log("Inactive: the mod's hook was disabled. Restart the game before enabling it again.");
        }
    }

    private bool Disable()
    {
        try
        {
            hook!.Disable();
            if (!hook.IsEnabled)
                return true;
            log("The hook provider still reports that the hook is enabled.");
        }
        catch (Exception error)
        {
            log($"Could not disable the field hook: {error.Message}");
        }

        State = HookState.Faulted;
        log("Fault: the field hook's state is uncertain. Save if possible, then close and reopen the game.");
        return false;
    }

    private bool MatchesInstalledWindow()
    {
        Span<byte> actual = stackalloc byte[site.Original.Length];
        return read(site.Rva, actual) && actual.SequenceEqual(installedWindow);
    }
}
