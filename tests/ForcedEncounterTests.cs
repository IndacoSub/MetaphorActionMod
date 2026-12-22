extern alias noforcedsquadbattle;

using System.Buffers.Binary;
using System.Text.Json;
using Metaphor.FieldCombat.Api;
using Xunit;
using AmbushMod = noforcedsquadbattle::Metaphor.FieldCombat.Mod;

namespace Metaphor.FieldCombat.Tests;

public sealed class ForcedEncounterTests
{
    [Theory]
    [InlineData(0x140000000L)]
    [InlineData(0x173400000L)]
    public void VerifiesTheOriginalEncounterPathAndRttiAtTheLoadedBase(long imageBase)
    {
        var image = CreateImage(imageBase);
        Assert.True(Baseline.VerifyForcedEncounter(imageBase, LoadedImage.XboxImageSize,
            imageBase + LoadedImage.XboxWorldSlot, image.Read, image.Log.Add), string.Join(Environment.NewLine, image.Log));
        Assert.Contains(image.Log, line => line.Contains("action 0x41 fldCharaAct_Encount"));
    }

    [Theory]
    [InlineData(0x697216)] // Enemy roster reader for the first update pass.
    [InlineData(0x69760D)] // Enemy roster reader for the second update pass.
    [InlineData(0x6815A8)]
    [InlineData(0x681621)] // Story/field state decision.
    [InlineData(0x68163A)] // Existing Encount action guard.
    [InlineData(0x68169B)] // Enemy category getter.
    [InlineData(0x6816B8)] // Other eligibility guards.
    [InlineData(0x6816C7)] // Category selector.
    [InlineData(0x6816CC)] // Enemy action guard.
    [InlineData(0x6816D4)] // Early rejection path.
    [InlineData(0x6816DB)] // Early path continuation.
    [InlineData(0x6816E4)] // Original route with no field HP charge.
    [InlineData(0x6817D5)]
    [InlineData(0x6817D7)]
    [InlineData(0x6817EB)]
    [InlineData(0x681808)]
    [InlineData(0x6036F3)]
    [InlineData(0x649590)]
    public void RejectsChangesToTheDispatchRequestOrNormalReaction(int rva)
    {
        const long imageBase = 0x140000000;
        var image = CreateImage(imageBase);
        image.SetCode(rva, [0xCC]);
        Assert.False(Baseline.VerifyForcedEncounter(imageBase, LoadedImage.XboxImageSize,
            imageBase + LoadedImage.XboxWorldSlot, image.Read, image.Log.Add));
    }

    [Theory]
    [InlineData(0x3119510)] // Encount RTTI name.
    [InlineData(0x19AEFC0)] // Action array getter slot.
    [InlineData(0x19B1CE8)] // Player damage dispatch slot.
    public void RejectsAChangedTypeOrVtableEntry(int rva)
    {
        const long imageBase = 0x140000000;
        var image = CreateImage(imageBase);
        image.DataAt(rva)[0] ^= 0xFF;
        Assert.False(Baseline.VerifyForcedEncounter(imageBase, LoadedImage.XboxImageSize,
            imageBase + LoadedImage.XboxWorldSlot, image.Read, image.Log.Add));
    }

    [Fact]
    public void RequiresTheExpectedWorldSlot()
    {
        const long imageBase = 0x140000000;
        var image = CreateImage(imageBase);
        Assert.False(Baseline.VerifyForcedEncounter(imageBase, LoadedImage.XboxImageSize,
            imageBase + LoadedImage.XboxWorldSlot + 8, image.Read, image.Log.Add));
    }

    [Fact]
    public void DoesNotRequireTheOutgoingHitDispatch()
    {
        const long imageBase = 0x140000000;
        var image = CreateImage(imageBase);
        image.SetCode(0x65D7F1, [0xCC]);
        Assert.True(Baseline.VerifyForcedEncounter(imageBase, LoadedImage.XboxImageSize,
            imageBase + LoadedImage.XboxWorldSlot, image.Read, image.Log.Add));
    }

    [Theory]
    [InlineData(SquadBattleAmbush.Default, true, (int)DamagePolicy.None)]
    [InlineData(SquadBattleAmbush.Never, false, (int)DamagePolicy.None)]
    [InlineData(SquadBattleAmbush.Never, true, (int)DamagePolicy.BlockForcedSquadBattle)]
    [InlineData(SquadBattleAmbush.Always, false, (int)DamagePolicy.None)]
    [InlineData(SquadBattleAmbush.Always, true, (int)DamagePolicy.ForceSquadBattleAmbush)]
    public void SetsTheEncounterPolicyOnlyForAnEnabledVerifiedHook(SquadBattleAmbush requested, bool active, int expected)
    {
        var policy = Mod.SelectPolicy(true, 1, true, true, true, requested, active);
        var damage = DamagePolicy.Personal | DamagePolicy.CompanionOne;
        Assert.Equal(damage | (DamagePolicy)expected, policy);
    }

    [Fact]
    public void BindsTheNativeAddressesRelativeToTheLoadedImage()
    {
        var program = Mod.ReadHookProgram(Baseline.ForcedEncounter, 0x176519FF0, 0x173400000, 0x85000);
        Assert.DoesNotContain(program, line => line.Contains('@'));
        Assert.Contains("dq 0x173A816E4", program);
        Assert.Contains("mov r11, 0x85008", program);
        Assert.Contains("mov r11, 0x85018", program);
        var precheck = Mod.ReadHookProgram(Baseline.EncounterPrecheck, 0x176519FF0, 0x173400000, 0x85000);
        Assert.DoesNotContain(precheck, line => line.Contains('@'));
        Assert.Contains("mov r11, 0x85028", precheck);
        Assert.Contains("mov r11, 0x85038", precheck);
    }

    [Fact]
    public void HasItsOwnOptionalReloadedManifest()
    {
        var assembly = typeof(AmbushMod).Assembly.GetName();
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "NoForcedSquadBattle", "ModConfig.json")));
        var manifest = config.RootElement;
        Assert.Equal(assembly.Name, manifest.GetProperty("ModId").GetString());
        Assert.Equal(assembly.Name + ".dll", manifest.GetProperty("ModDll").GetString());
        Assert.Equal(assembly.Version!.ToString(3), manifest.GetProperty("ModVersion").GetString());
        Assert.False(manifest.GetProperty("IsLibrary").GetBoolean());
        Assert.Contains(manifest.GetProperty("ModDependencies").EnumerateArray(), dependency =>
            dependency.GetString() == "indacosub.metaphor.fieldcombat");
    }

    [Fact]
    public void ReloadedAmbushChoicesMatchTheParserAndRetainThePreviousDefault()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "NoForcedSquadBattle", "ConfigSchema.json")));
        var configuration = config.RootElement.GetProperty("Configurations")[0];
        var setting = configuration.GetProperty("Properties")[0];
        Assert.Equal("Config.json", configuration.GetProperty("FileName").GetString());
        Assert.Equal("AmbushMode", setting.GetProperty("Name").GetString());
        Assert.Equal("Never", setting.GetProperty("DefaultValue").GetString());
        Assert.Equal(Enum.GetNames<SquadBattleAmbush>(), setting.GetProperty("Values").EnumerateArray().Select(value =>
            value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetProperty("Name").GetString()));

        try
        {
            Assert.Equal(SquadBattleAmbush.Never, AmbushMod.LoadAmbushMode(path));
            File.WriteAllText(path, "{}");
            Assert.Equal(SquadBattleAmbush.Never, AmbushMod.LoadAmbushMode(path));
            foreach (var mode in Enum.GetValues<SquadBattleAmbush>())
            {
                File.WriteAllText(path, JsonSerializer.Serialize(new { AmbushMode = mode.ToString() }));
                Assert.Equal(mode, AmbushMod.LoadAmbushMode(path));
            }
            foreach (var bad in new[] { "[]", "{\"AmbushMode\":0}", "{\"AmbushMode\":null}", "{\"AmbushMode\":\"Unknown\"}" })
            {
                File.WriteAllText(path, bad);
                Assert.Throws<JsonException>(() => AmbushMod.LoadAmbushMode(path));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static XboxMenuImage CreateImage(long imageBase)
    {
        var image = new XboxMenuImage(imageBase);
        image.AddType(0x19AF780, 0x19AC060, 0x3119500, ".?AVfldCharaAct_Encount@fld@app@@\0"u8, imageBase);
        BinaryPrimitives.WriteInt64LittleEndian(image.DataAt(0x19AEFC0), imageBase + 0x649590);
        BinaryPrimitives.WriteInt64LittleEndian(image.DataAt(0x19B1CE8), imageBase + 0x6815A0);
        image.SetCode(0x697216, Convert.FromHexString("488B7320488B7B18483BFE7416488B0FC5F828CE488B01FF50184883C708483BFE75EA"));
        image.SetCode(0x6975F6, Convert.FromHexString("488B7320488B7B18483BFE7416488B0FC5F828CE488B01FF50204883C708483BFE75EA"));
        image.SetCode(0x6815A0, Convert.FromHexString("44894C24205556574881ECB000000083BA080A000000418BE8488BF2488BF9" +
            "0F856504000083BA68310000030F8558040000488B01FF507085C00F844A040000488B0D6188A902"));
        image.SetCode(0x68161A, Convert.FromHexString("E871A4F2FF84C00F84AD000000488D8F80280000BA41000000E80867F0FF84C00F8594000000" +
            "33C9B301E8E71E0300488BCF440FB6F0E88B38FCFF488B0DEC87A9028BD04881C130020100E8B6DDF0FF440FB6784D" +
            "4584FF751844387868740F83BF18360000027506440FB6FBEB034532FF488BCEE8ACEFFDFF488BCE440FB6E0E800E6FDFF" +
            "83F802488D8E80280000BA35000000410F94C5E88866F0FF4584FF75134584F6750E4584E47509"));
        image.SetCode(0x6816C7, Convert.FromHexString("4584ED750484C0741432DBEB0B33C9E8551E0300440FB6F04584F6740233ED488B17488BCFFF5270" +
            "4C8B078BCD3BC50F42C82BC1488BCF8BD041FF5068"));
        image.SetCode(0x6817CA, Convert.FromHexString("4584F60F851E01000084DB7431" +
            "4889742438488D8F80280000C744243002000000BA41000000C5F810442430C5F81187D8540000" +
            "E80D1EF8FFE9FF0000004584FF742A488D4F10488D542430C5F97F742430"));
        image.SetCode(0x6036F3, Convert.FromHexString("488D4E08488B01488B5010443B71087308FFD24A8D04F0"));
        image.SetCode(0x649590, [0x48, 0x8D, 0x41, 0x10, 0xC3]);
        return image;
    }
}
