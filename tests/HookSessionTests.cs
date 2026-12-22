extern alias companion;
extern alias personal;

using System.Buffers.Binary;
using System.Text.Json;
using Metaphor.FieldCombat.Api;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Xunit;
using CompanionMod = companion::Metaphor.FieldCombat.Mod;
using PersonalMod = personal::Metaphor.FieldCombat.Mod;

namespace Metaphor.FieldCombat.Tests;

public sealed class HookSessionTests
{
    [Theory]
    [InlineData("")]
    [InlineData("PersonalDamage")]
    [InlineData("CompanionDamage")]
    public void EachManifestMatchesItsDllAndSharesTheSameApi(string folder)
    {
        var type = folder switch
        {
            "PersonalDamage" => typeof(PersonalMod),
            "CompanionDamage" => typeof(CompanionMod),
            _ => typeof(Mod),
        };
        var assembly = type.Assembly;
        var configFolder = Path.Combine(AppContext.BaseDirectory, folder);
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(configFolder, "ModConfig.json")));
        var manifest = config.RootElement;
        Assert.Equal(assembly.GetName().Name + ".dll", manifest.GetProperty("ModDll").GetString());
        Assert.Equal(assembly.GetName().Name, manifest.GetProperty("ModId").GetString());
        Assert.Equal(assembly.GetName().Version!.ToString(3), manifest.GetProperty("ModVersion").GetString());
        Assert.Equal("metaphor.exe", Assert.Single(manifest.GetProperty("SupportedAppId").EnumerateArray()).GetString());
        var dependencies = manifest.GetProperty("ModDependencies").EnumerateArray().Select(value => value.GetString());
        Assert.Equal(folder.Length > 0 ? ["indacosub.metaphor.fieldcombat", "reloaded.sharedlib.hooks"] : ["reloaded.sharedlib.hooks"], dependencies);
        Assert.False(manifest.GetProperty("IsLibrary").GetBoolean());
        Assert.False(manifest.GetProperty("IsUniversalMod").GetBoolean());

        Assert.Contains(assembly.GetReferencedAssemblies(), reference => reference.FullName == typeof(IFieldCombatSettings).Assembly.FullName);
        if (folder.Length > 0)
            Assert.Empty(assembly.GetManifestResourceNames());
        else
            Assert.Equal(new[] { typeof(IFieldCombatSettings), typeof(IFieldVisualSettings) }, new Mod().GetTypes());
    }

    [Theory]
    [InlineData("GaugeHook.asm", "lea eax, [rdx+1]", "cmp [rsp+0x208], r11")]
    [InlineData("DamageHook.asm", "mov ebx, 1", "cmp [rsp+0x208], r11")]
    [InlineData("CompanionHook.asm", "cmp r11d, 0", "cmp [rsp+0x200], r11")]
    public void TheCoreBuildsEachProgramWithTheSharedPolicyAndCorrectStackOffset(string programName, string instruction, string stackCheck)
    {
        var site = programName switch
        {
            "GaugeHook.asm" => Baseline.Gauge,
            "DamageHook.asm" => Baseline.PersonalDamage,
            _ => Baseline.CompanionDamage,
        };
        Assert.Equal(programName, site.Program);
        var program = Mod.ReadHookProgram(site, 0x143119FF0, 0x140000000, 0x130000000);
        Assert.Contains(instruction, program);
        Assert.Contains(stackCheck, program);
        Assert.Contains("mov r11, 0x143119FF0", program);
        Assert.Contains("mov r11, 0x1419B0A78", program);
        Assert.Contains("mov r11, 0x1419B10A8", program);
        Assert.Contains("mov r11, 0x14065D7F7", program);
        Assert.Contains("mov r11, 0x130000000", program);
        Assert.DoesNotContain(program, line => line.Contains('@'));
        Assert.Equal(site == Baseline.CompanionDamage ? AsmHookBehaviour.DoNotExecuteOriginal : AsmHookBehaviour.ExecuteFirst, site.Behaviour);
    }

    [Theory]
    [InlineData(false, null, true, true, true, (int)DamagePolicy.None)]
    [InlineData(true, 0, true, true, true, (int)(DamagePolicy.Personal | DamagePolicy.CompanionZero))]
    [InlineData(true, 1, true, true, true, (int)(DamagePolicy.Personal | DamagePolicy.CompanionOne))]
    [InlineData(true, 1, false, true, true, (int)DamagePolicy.Personal)]
    [InlineData(false, 1, true, false, true, (int)DamagePolicy.None)]
    [InlineData(false, 1, true, true, false, (int)DamagePolicy.None)]
    [InlineData(false, 0, true, false, true, (int)DamagePolicy.CompanionZero)]
    public void PoliciesRequireTheHooksThatImplementThem(bool personal, int? companion, bool gauge, bool damage, bool guard, int expected) =>
        Assert.Equal((DamagePolicy)expected, Mod.SelectPolicy(personal, companion, gauge, damage, guard));

    [Fact]
    public void TheCompanionConfigSchemaAndParserUseTheSameRange()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "CompanionDamage", "ConfigSchema.json")));
        var configuration = config.RootElement.GetProperty("Configurations")[0];
        var setting = configuration.GetProperty("Properties")[0];
        var slider = setting.GetProperty("Slider");
        Assert.Equal("Config.json", configuration.GetProperty("FileName").GetString());
        Assert.Equal("MaximumHp", setting.GetProperty("Name").GetString());
        Assert.Equal(0, setting.GetProperty("DefaultValue").GetInt32());
        Assert.Equal(0, slider.GetProperty("Minimum").GetDouble());
        Assert.Equal(1, slider.GetProperty("Maximum").GetDouble());

        try
        {
            Assert.Equal(0, CompanionMod.LoadLimit(path));
            File.WriteAllText(path, "{}");
            Assert.Equal(0, CompanionMod.LoadLimit(path));
            File.WriteAllText(path, "{\"MaximumHp\":1}");
            Assert.Equal(1, CompanionMod.LoadLimit(path));
            File.WriteAllText(path, "{\"MaximumHp\":0}");
            Assert.Equal(0, CompanionMod.LoadLimit(path));
            File.WriteAllText(path, "{\"MaximumHp\":2}");
            Assert.Throws<JsonException>(() => CompanionMod.LoadLimit(path));
            File.WriteAllText(path, "{\"MaximumHp\":\"1\"}");
            Assert.Throws<JsonException>(() => CompanionMod.LoadLimit(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HandlesProviderWhoseActivateDoesNotSetIsEnabled(bool personalDamage)
    {
        var fixture = new Fixture(personalDamage);
        fixture.Install();
        Assert.False(fixture.LoaderHook.IsEnabled);
        Assert.Equal(HookState.Active, fixture.Session.State);

        fixture.Session.Suspend();
        Assert.Equal(HookState.Suspended, fixture.Session.State);
        fixture.Session.Resume();
        Assert.True(fixture.LoaderHook.IsEnabled);
        Assert.Equal(HookState.Active, fixture.Session.State);
    }

    [Fact]
    public void IgnoresRepeatedRequestsAndCannotRestartAfterStop()
    {
        var fixture = new Fixture();
        fixture.Session.Resume();
        fixture.Install();
        fixture.Install();
        fixture.Session.Suspend();
        fixture.Session.Suspend();
        fixture.Session.Resume();
        fixture.Session.Resume();
        fixture.Session.Stop();
        fixture.Session.Stop();
        fixture.Session.Resume();
        fixture.Install();

        Assert.Equal(1, fixture.Prepares);
        Assert.Equal(1, fixture.LoaderHook.Activations);
        Assert.Equal(1, fixture.LoaderHook.Enables);
        Assert.Equal(2, fixture.LoaderHook.Disables);
        Assert.Equal(HookState.Stopped, fixture.Session.State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(16)]
    public void RefusesToPrepareOverChangedInstructions(int offset)
    {
        var fixture = new Fixture();
        fixture.Window[offset] ^= 0xFF;
        fixture.Install();
        Assert.Equal(0, fixture.Prepares);
        Assert.Equal(0, fixture.LoaderHook.Activations);
        Assert.Equal(HookState.Stopped, fixture.Session.State);
    }

    [Fact]
    public void RefusesToInstallOverAnAlreadyActivatedInstance()
    {
        var fixture = new Fixture();
        fixture.Install();
        var duplicate = new HookSession(Baseline.Gauge, fixture.Read, fixture.Log.Add);
        duplicate.Install(fixture.Prepare);
        Assert.Equal(1, fixture.Prepares);
        Assert.Equal(HookState.Active, fixture.Session.State);
        Assert.Equal(HookState.Stopped, duplicate.State);
        Assert.Equal(0, fixture.LoaderHook.Disables);
    }

    [Fact]
    public void RechecksCodeBetweenPreparationAndActivation()
    {
        var fixture = new Fixture();
        fixture.OnPrepare = () => fixture.Window[0] = 0xCC;
        fixture.Install();
        Assert.Equal(1, fixture.Prepares);
        Assert.Equal(0, fixture.LoaderHook.Activations);
        Assert.Equal(0, fixture.LoaderHook.Disables);
        Assert.Contains(fixture.Log, line => line.Contains("changed during preparation"));
    }

    [Fact]
    public void HandlesAMissingOrThrowingHookProvider()
    {
        var fixture = new Fixture();
        var missing = new HookSession(Baseline.Gauge, fixture.Read, fixture.Log.Add);
        missing.Install(() => null!);
        fixture.OnPrepare = () => throw new InvalidOperationException("assembly could not be prepared");
        fixture.Install();
        Assert.Equal(HookState.Stopped, missing.State);
        Assert.Equal(HookState.Stopped, fixture.Session.State);
        Assert.Equal(0, fixture.LoaderHook.Activations);
        Assert.Equal(0, fixture.LoaderHook.Disables);
    }

    [Theory]
    [InlineData(0, 0xCC)]  // Invalid entry instruction.
    [InlineData(7, 0xF4)]  // Bad displacement padding.
    [InlineData(8, 0xCC)]  // Original instruction past the jump changed.
    [InlineData(3, 0x00)]  // Target now points into the displaced instructions.
    public void DisablesAfterAnUnexpectedActivationWindow(int index, byte value)
    {
        var fixture = new Fixture();
        fixture.LoaderHook.AfterActivation = () => fixture.Window[index] = value;
        fixture.Install();
        Assert.Equal(1, fixture.LoaderHook.Disables);
        Assert.Equal(HookState.Stopped, fixture.Session.State);
        Assert.DoesNotContain(fixture.Log, line => line.StartsWith("Active:"));
    }

    [Theory]
    [InlineData(5)] // The only padding byte at the damage store.
    [InlineData(6)] // First original byte immediately after the store.
    public void DisablesTheDamageHookIfItsPaddingOrFollowingCodeDiffers(int offset)
    {
        var fixture = new Fixture(personalDamage: true);
        fixture.LoaderHook.AfterActivation = () => fixture.Window[offset] = 0xCC;
        fixture.Install();
        Assert.Equal(HookState.Stopped, fixture.Session.State);
        Assert.Equal(1, fixture.LoaderHook.Disables);
        Assert.DoesNotContain(fixture.Log, line => line.StartsWith("Active:"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisablesAfterAnActivationExceptionEvenIfTheProviderFlagIsUnset(bool unreadable)
    {
        var fixture = new Fixture();
        fixture.LoaderHook.AfterActivation = () =>
        {
            if (unreadable)
                fixture.Readable = false;
            else
                throw new InvalidOperationException("activation failed after writing");
        };
        fixture.Install();
        Assert.Equal(1, fixture.LoaderHook.Disables);
        Assert.Equal(HookState.Stopped, fixture.Session.State);
    }

    [Fact]
    public void ReportsAnUncertainDisableAndRetriesCleanupOnClose()
    {
        var fixture = new Fixture();
        fixture.LoaderHook.AfterActivation = () => throw new InvalidOperationException("partial activation");
        fixture.LoaderHook.FailDisable = true;
        fixture.Install();
        Assert.Equal(HookState.Faulted, fixture.Session.State);
        Assert.Contains(fixture.Log, line => line.StartsWith("Fault:"));
        Assert.DoesNotContain(fixture.Log, line => line.StartsWith("Inactive:"));
        fixture.Session.Resume();
        Assert.Equal(0, fixture.LoaderHook.Enables);

        fixture.LoaderHook.FailDisable = false;
        fixture.Session.Stop();
        Assert.Equal(2, fixture.LoaderHook.Disables);
        Assert.Equal(HookState.Stopped, fixture.Session.State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(10)]
    public void RefusesToResumeOnceAnotherModChangesTheSite(int offset)
    {
        var fixture = new Fixture();
        fixture.Install();
        fixture.Session.Suspend();
        fixture.Window[offset] ^= 0xFF;
        fixture.Session.Resume();
        Assert.Equal(HookState.Stopped, fixture.Session.State);
        Assert.Equal(0, fixture.LoaderHook.Enables);
        Assert.Contains(fixture.Log, line => line.Contains("Restart the game"));
    }

    [Fact]
    public void RefusesToResumeWhenTheSiteIsUnreadable()
    {
        var fixture = new Fixture();
        fixture.Install();
        fixture.Session.Suspend();
        fixture.Readable = false;
        fixture.Session.Resume();
        Assert.Equal(HookState.Stopped, fixture.Session.State);
        Assert.Equal(0, fixture.LoaderHook.Enables);
    }

    [Fact]
    public void CanSuspendItsOwnTrampolineAfterAnotherModChangesTheEntry()
    {
        var fixture = new Fixture();
        fixture.Install();
        fixture.Window[0] = 0xCC;
        fixture.Session.Suspend();
        Assert.Equal(HookState.Stopped, fixture.Session.State);
        Assert.Equal(1, fixture.LoaderHook.Disables);
        Assert.Equal(0xCC, fixture.Window[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisablesAnUnconfirmedResume(bool throws)
    {
        var fixture = new Fixture();
        fixture.Install();
        fixture.Session.Suspend();
        fixture.LoaderHook.IgnoreEnable = !throws;
        fixture.LoaderHook.FailEnable = throws;
        fixture.Session.Resume();
        Assert.Equal(HookState.Stopped, fixture.Session.State);
        Assert.Equal(2, fixture.LoaderHook.Disables);
        Assert.False(fixture.LoaderHook.IsEnabled);
    }

    [Fact]
    public void DoesNotClaimSuspensionIfTheProviderLeavesTheHookEnabled()
    {
        var fixture = new Fixture();
        fixture.Install();
        fixture.Session.Suspend();
        fixture.Session.Resume();
        fixture.LoaderHook.IgnoreDisable = true;
        fixture.Session.Suspend();
        Assert.Equal(HookState.Faulted, fixture.Session.State);
        Assert.True(fixture.LoaderHook.IsEnabled);
    }

    [Fact]
    public void ClosingWhileSuspendedKeepsTheHookDisabled()
    {
        var fixture = new Fixture();
        fixture.Install();
        fixture.Session.Suspend();
        fixture.Session.Stop();
        fixture.Session.Resume();
        Assert.Equal(HookState.Stopped, fixture.Session.State);
        Assert.Equal(1, fixture.LoaderHook.Disables);
        Assert.Equal(0, fixture.LoaderHook.Enables);
    }

    private sealed class Fixture
    {
        private readonly HookSite site;
        internal byte[] Window { get; }
        internal bool Readable { get; set; } = true;
        internal Action? OnPrepare { get; set; }
        internal int Prepares { get; private set; }
        internal FakeHook LoaderHook { get; }
        internal HookSession Session { get; }
        internal List<string> Log { get; } = [];

        internal Fixture(bool personalDamage = false)
        {
            site = personalDamage ? Baseline.PersonalDamage : Baseline.Gauge;
            Window = site.Original.ToArray();
            LoaderHook = new FakeHook(Window, site.Length);
            Session = new HookSession(site, Read, Log.Add);
        }

        internal bool Read(int rva, Span<byte> bytes)
        {
            Assert.Equal(site.Rva, rva);
            if (!Readable)
                return false;
            Window.AsSpan(0, bytes.Length).CopyTo(bytes);
            return true;
        }

        internal IAsmHook Prepare()
        {
            Prepares++;
            OnPrepare?.Invoke();
            return LoaderHook;
        }

        internal void Install() => Session.Install(Prepare);
    }

    private sealed class FakeHook(byte[] window, int length) : IAsmHook
    {
        public bool IsEnabled { get; private set; }
        internal int Activations { get; private set; }
        internal int Enables { get; private set; }
        internal int Disables { get; private set; }
        internal Action? AfterActivation { get; set; }
        internal bool FailDisable { get; set; }
        internal bool IgnoreDisable { get; set; }
        internal bool FailEnable { get; set; }
        internal bool IgnoreEnable { get; set; }

        public IAsmHook Activate()
        {
            Activations++;
            window[0] = 0xE9;
            BinaryPrimitives.WriteInt32LittleEndian(window.AsSpan(1), 0x100000);
            window.AsSpan(5, length - 5).Fill(0x90);
            AfterActivation?.Invoke();
            return this;
        }

        public void Enable()
        {
            Enables++;
            if (!IgnoreEnable)
                IsEnabled = true;
            if (FailEnable)
                throw new InvalidOperationException("enable error after writing");
        }

        public void Disable()
        {
            Disables++;
            if (FailDisable)
                throw new InvalidOperationException("disable failed");
            if (!IgnoreDisable)
                IsEnabled = false;
        }
    }
}
