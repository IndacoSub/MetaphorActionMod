extern alias menuopacity;

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Metaphor.FieldCombat.Api;
using Xunit;
using OpacityMod = menuopacity::Metaphor.FieldCombat.Mod;
using XboxImage = Metaphor.FieldCombat.Tests.BaselineTests.XboxImage;

namespace Metaphor.FieldCombat.Tests;

public sealed class UiVisualTests
{
    private const int TypeRva = 0x311A800;
    private const int LocatorRva = 0x19B6400;
    private const int TableRva = 0x19B6508;
    private const int DrawRva = 0x652010;
    private const string DrawType = ".?AV?$_Func_impl_no_alloc@VCallable@@XPEBDAEBUSSAppRenderArg@ui@fw@@@std@@";

    [Fact]
    public void MenuOpacityRequiresOnlyTheBaseMod()
    {
        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MenuOpacity", "ModConfig.json")));
        var manifest = config.RootElement;
        var assembly = typeof(OpacityMod).Assembly.GetName();
        Assert.Equal(assembly.Name, manifest.GetProperty("ModId").GetString());
        Assert.Equal(assembly.Name + ".dll", manifest.GetProperty("ModDll").GetString());
        Assert.Equal(assembly.Version!.ToString(3), manifest.GetProperty("ModVersion").GetString());
        Assert.Equal(new[] { "indacosub.metaphor.fieldcombat" },
            manifest.GetProperty("ModDependencies").EnumerateArray().Select(value => value.GetString()));
    }

    [Fact]
    public void TheOpacitySliderAndConfigUseTheSameRange()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "MenuOpacity", "ConfigSchema.json")));
        var configuration = schema.RootElement.GetProperty("Configurations")[0];
        var setting = configuration.GetProperty("Properties")[0];
        Assert.Equal("Config.json", configuration.GetProperty("FileName").GetString());
        Assert.Equal("OpacityPercent", setting.GetProperty("Name").GetString());
        Assert.Equal(IFieldVisualSettings.DefaultMenuOpacity, setting.GetProperty("DefaultValue").GetInt32());
        Assert.Equal(IFieldVisualSettings.MinimumMenuOpacity, setting.GetProperty("Slider").GetProperty("Minimum").GetDouble());
        Assert.Equal(100, setting.GetProperty("Slider").GetProperty("Maximum").GetDouble());
        try
        {
            Assert.Equal(30, OpacityMod.LoadOpacity(path));
            File.WriteAllText(path, "{}");
            Assert.Equal(30, OpacityMod.LoadOpacity(path));
            foreach (var percentage in new[] { 15, 30, 37, 85, 100 })
            {
                File.WriteAllText(path, $$"""{"OpacityPercent":{{percentage}}}""");
                Assert.Equal(percentage, OpacityMod.LoadOpacity(path));
            }
            foreach (var legacy in new[] { 0, 14 })
            {
                File.WriteAllText(path, $$"""{"OpacityPercent":{{legacy}}}""");
                Assert.Equal(15, OpacityMod.LoadOpacity(path));
            }
            foreach (var invalid in new[] { "-1", "101", "12.5", "\"85\"", "null" })
            {
                File.WriteAllText(path, $$"""{"OpacityPercent":{{invalid}}}""");
                Assert.Throws<JsonException>(() => OpacityMod.LoadOpacity(path));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void AnUnchangedOpacityDoesNotRequireTheVisualHook()
    {
        var reads = 0;
        var visuals = new FieldUiVisuals(XboxImage.DefaultBase, LoadedImage.XboxImageSize,
            (int rva, Span<byte> bytes) => { reads++; return false; }, _ => { });
        Assert.True(visuals.SetMenuOpacity(100));
        Assert.True(visuals.SetMenuOpacity(false));
        Assert.False(visuals.SetMenuOpacity(-1));
        Assert.False(visuals.SetMenuOpacity(0));
        Assert.False(visuals.SetMenuOpacity(14));
        Assert.False(visuals.SetMenuOpacity(101));
        Assert.Equal(0, reads);
        Assert.False(visuals.SetMenuOpacity(15));
        Assert.True(reads > 0);
    }

    [Theory]
    [InlineData("parts_camp_items", true, false)]
    [InlineData("parts_camp_items_mask", true, true)]
    [InlineData("campTop_stencil", true, true)]
    [InlineData("icon/minimap_icon", false, false)]
    [InlineData("title_setting", false, false)]
    public void ClassifiesTabPartsAndMasks(string name, bool camp, bool mask)
    {
        var part = UiSpriteRules.Classify(Encoding.ASCII.GetBytes(name));
        Assert.Equal(camp, part.Camp);
        Assert.Equal(mask, part.Mask);
    }

    [Fact]
    public void RecognizesTabCallbackPartsWithOrdinaryNames()
    {
        Assert.True(UiSpriteRules.Classify("backdrop"u8, campOwner: true).Camp);
        Assert.False(UiSpriteRules.IsSymbol("text with spaces"u8));
        Assert.False(UiSpriteRules.IsSymbol(new byte[UiSpriteRules.MaxName]));
    }

    [Theory]
    [InlineData("camp_bg_dungeon", "camp_bg_dungeon", "bg", 1, 15, 38)]
    [InlineData("camp_bg_dungeon", "camp_bg_dungeon", "bg", 1, 30, 77)]
    [InlineData("camp_noise_resaize", "camp_noise", "grain", 1, 50, 128)]
    [InlineData("camp_top", "camp_top", "menu_body", 1, 85, 217)]
    [InlineData("camp_top_pc", "camp_top_pc", "body", 1, 100, 255)]
    [InlineData("cursor_anime", "paint_anime", "paint", 1, 50, 128)]
    [InlineData("camp_top", "camp_top", "paint_mask", 1, 0, 255)]
    [InlineData("camp_top", "camp_top", "paint", 8, 0, 255)]
    [InlineData("camp_top", "camp_top", "parent", 0, 0, 255)]
    public void ScalesNativeTabPartsAndLeavesMaskAndParentOpacityIntact(string atlas, string animation, string name,
        int type, int percentage, int expected)
    {
        var part = UiSpriteRules.ClassifyNativePart(Encoding.ASCII.GetBytes(atlas), Encoding.ASCII.GetBytes(animation),
            Encoding.ASCII.GetBytes(name));
        Assert.True(part.Camp);
        Assert.Equal(expected, UiSpriteRules.NativeOpacity(part, type, 255, percentage));
        Assert.Equal(0x100, UiSpriteRules.NativeOpacity(part, type, 0x100, percentage));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(0x15A7B61, false)]
    [InlineData(0x15A7D09, false)]
    [InlineData(0x15A7F21, false)]
    [InlineData(0x15A80B0, false)]
    [InlineData(0x15A8309, false)]
    public void ChecksTheNativeOpacityProducerAndAllSetterPaths(int changed, bool expected)
    {
        var code = new LoadedImage.Section(".reloc", 0x15A7000, 0x2000, 0x60000020);
        var original = new byte[code.Length];
        Put(0x15A7ABC, "498B4650498B7E084C8B6848488B7F08");
        Put(0x15A7AF4, "48631C8133C0488D4D6048898528010000488985300100004803DF4889853801000048898540010000");
        Put(0x15A7B4D, "488BC8488945D048C1E00541BA020000004803C6488945104C8D04C949C1E0044863004D03C74803C74889453048894560");
        Put(0x15A7B9D, "83E10874060FB7530AEB05410FB7500E85C9440FBFE2BB040000004489642434");
        Put(0x15A7D07, "0FBAE61073090FB7034883C302EB05410FB740106689442424");
        Put(0x15A7F21, "8B45B00FBF4C242489456C8B442434894570");
        Put(0x15A804C, "0FB6D1498BCF0F118528010000410F104424180F1185380100000FBF400C898548010000498B07FF5008");
        Put(0x15A80A2, "488B5530498BCFE8627EFFFF0FBF542424498BCF85C07407C685B000000000498B07FF5008");
        Put(0x15A8300, "498B070FB6D1498BCFFF5008");
        if (changed != 0)
            original[changed - code.Rva] ^= 0xCC;
        var layout = new XboxUiLayout([code], code, default, default, default, 0, 0);
        var baseline = new UiRenderBaseline(XboxImage.DefaultBase, Read, layout, _ => { });
        Assert.Equal(expected, baseline.VerifyPartOpacity());

        void Put(int rva, string bytes) => Convert.FromHexString(bytes).CopyTo(original.AsSpan(rva - code.Rva));
        bool Read(int rva, Span<byte> bytes)
        {
            if (!code.Contains(rva, bytes.Length))
                return false;
            original.AsSpan(rva - code.Rva, bytes.Length).CopyTo(bytes);
            return true;
        }
    }

    [Fact]
    public void BindsTheNativeVisualPolicyAndCallback()
    {
        var program = FieldUiVisuals.ReadPartProgram(0x50000, 0xF0000);
        Assert.Contains("mov rax, 0x50000", program);
        Assert.Contains("mov rax, 0xF0000", program);
        Assert.DoesNotContain(program, line => line.Contains('@'));
    }

    [Theory]
    [InlineData(85, 217, 109, 54, 0)]
    [InlineData(37, 94, 47, 24, 0)]
    [InlineData(100, 255, 128, 64, 0)]
    [InlineData(0, 0, 0, 0, 0)]
    public void OnlyTheFourAlphaBytesInTheCopiedQuadAreChanged(int percent, int a, int b, int c, int d)
    {
        var original = MakeQuad();
        var copy = original.ToArray();
        Assert.True(UiSpriteRules.TryScaleAlpha(copy, percent));
        Assert.Equal(new byte[] { (byte)a, (byte)b, (byte)c, (byte)d },
            new[] { copy[15], copy[39], copy[63], copy[87] });
        for (var i = 0; i < original.Length; i++)
            if (i is not (15 or 39 or 63 or 87))
                Assert.Equal(original[i], copy[i]);
        Assert.Equal(255, original[15]);
    }

    [Theory]
    [InlineData("size")]
    [InlineData("flags")]
    [InlineData("uv")]
    [InlineData("position")]
    [InlineData("percent")]
    public void LeavesAnUnrecognizedRenderArgumentUntouched(string failure)
    {
        var argument = MakeQuad();
        var percent = 85;
        switch (failure)
        {
            case "size": argument = argument[..^1]; break;
            case "flags": argument[0x74] = 3; break;
            case "uv": BinaryPrimitives.WriteSingleLittleEndian(argument.AsSpan(16), 8192); break;
            case "position": BinaryPrimitives.WriteSingleLittleEndian(argument, float.NaN); break;
            case "percent": percent = 101; break;
        }
        var original = argument.ToArray();
        Assert.False(UiSpriteRules.TryScaleAlpha(argument, percent));
        Assert.Equal(original, argument);
    }

    [Theory]
    [InlineData(DrawType, true)]
    [InlineData(".?AV?$_Func_impl_no_alloc@VCallable@@XPEBDAEBUSSAppRenderArg@45@@std@@", true)]
    [InlineData(".?AV?$_Func_impl_no_alloc@VCallable@@HPEBDAEBUSSAppRenderArg@ui@fw@@@std@@", false)]
    [InlineData(".?AV?$_Func_impl_no_alloc@VCallable@@XPEBDAEBUSSAppRenderArg@ui@fw@@H@std@@", false)]
    [InlineData(".?AV?$_Func_impl_no_alloc@VCallable@@XPEBDAEAUSSAppRenderArg@ui@fw@@@std@@", false)]
    public void RequiresTheReturnAndBothParameterTypesOfTheRenderCallback(string type, bool accepted) =>
        Assert.Equal(accepted, UiRenderBaseline.IsDrawType(type));

    [Theory]
    [InlineData(0x140000000L)]
    [InlineData(0x173400000L)]
    public void ResolvesThePrimaryVtableAndUsesTheMsvcDrawSlot(long imageBase)
    {
        var image = MakeImage(imageBase);
        var baseline = Open(imageBase, image);
        var slot = Assert.Single(baseline.FindDrawSlots());
        Assert.Equal(TableRva + 0x10, slot.Rva);
        Assert.Equal(imageBase + DrawRva, slot.Original);
        Assert.Equal(DrawType, slot.Type);
        Assert.Equal(0x48, slot.OriginalCode[0]);
        Assert.Contains(image.Log, line => line.Contains("descriptor=.xpdata") && line.Contains("root=+0x3119E28"));
    }

    [Theory]
    [InlineData("extra parameter")]
    [InlineData("non-primary vtable")]
    [InlineData("foreign function")]
    [InlineData("jump stub")]
    [InlineData("different type info")]
    [InlineData("unreadable data")]
    public void RejectsUnverifiedDrawSlots(string failure)
    {
        var image = MakeImage(XboxImage.DefaultBase);
        switch (failure)
        {
            case "extra parameter":
                Encoding.ASCII.GetBytes(DrawType.Replace("@@@std@@", "@@H@std@@", StringComparison.Ordinal) + "\0")
                    .CopyTo(image.DataAt(TypeRva + 16));
                break;
            case "non-primary vtable": BinaryPrimitives.WriteInt32LittleEndian(image.DataAt(LocatorRva + 4), 8); break;
            case "foreign function": BinaryPrimitives.WriteInt64LittleEndian(image.DataAt(TableRva + 0x10), 0x130000000L); break;
            case "jump stub": image.SetCode(DrawRva, [0xE9]); break;
            case "different type info": image.DataAt(TypeRva)[0] ^= 0x08; break;
            case "unreadable data": image.Unreadable = 0x3119000; break;
        }
        Assert.Empty(Open(XboxImage.DefaultBase, image).FindDrawSlots());
    }

    [Fact]
    public void AllowsAnOrdinaryStlForwardingThunkInsideTheImage()
    {
        var image = MakeImage(XboxImage.DefaultBase);
        image.SetCode(DrawRva, [0xE9, 0x10, 0, 0, 0]);
        var slot = Assert.Single(Open(XboxImage.DefaultBase, image).FindDrawSlots());
        Assert.Equal(XboxImage.DefaultBase + DrawRva, slot.Original);
    }

    private static byte[] MakeQuad()
    {
        var bytes = new byte[UiSpriteRules.ArgumentSize];
        bytes.AsSpan(12, 4).Fill(127);
        bytes[15] = 255;
        bytes[39] = 128;
        bytes[63] = 64;
        return bytes;
    }

    private static UiRenderBaseline Open(long imageBase, XboxMenuImage image)
    {
        var layout = XboxUiLayout.Find(imageBase, LoadedImage.XboxImageSize, image.Read, image.Log.Add);
        Assert.NotNull(layout);
        return new(imageBase, image.Read, layout, image.Log.Add);
    }

    private static XboxMenuImage MakeImage(long imageBase)
    {
        var image = new XboxMenuImage(imageBase);
        image.AddType(TableRva, LocatorRva, TypeRva, Encoding.ASCII.GetBytes(DrawType + "\0"), imageBase);
        for (var i = 0; i < 6; i++)
            BinaryPrimitives.WriteInt64LittleEndian(image.DataAt(TableRva + i * 8), imageBase + 0x652000 + i * 8);
        image.SetCode(DrawRva, [0x48, 0x83, 0xEC, 0x28, 0x90]);

        return image;
    }
}
