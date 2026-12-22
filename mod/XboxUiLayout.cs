using System.Buffers.Binary;
using static Metaphor.FieldCombat.LoadedImage;

namespace Metaphor.FieldCombat;

internal sealed record XboxUiLayout(List<Section> Sections, Section Code, Section TypeDescriptors, Section Locators,
    Section Tables, long TypeInfo, int Root)
{
    internal const int RootSlot = 0x3119E28;
    internal const int CampUpdate = 0x5F1290;
    internal const int RootVtable = 0x19AAEE0;
    internal const int PlayerVtable = 0x19B1B18;
    private const int InputLock = 0x8E7080;
    private const int EnemyFacing = 0x8E6F10;

    private readonly record struct Rtti(Section Table, Section Locator, Section Type, long TypeInfo);

    internal static XboxUiLayout? Find(long imageBase, int imageSize, ReadImage read, Action<string> log)
    {
        if (imageSize != XboxImageSize || imageBase < 0x10000 || (imageBase & 0xFFF) != 0 ||
            imageBase > 0x800000000000L - imageSize || !TryReadSections(read, imageSize, out var sections))
        {
            log($"XBOX_UI invalid image or sections size=0x{imageSize:X}.");
            return null;
        }

        var code = sections.Find(section => section.ReadableCode && section.Contains(InputLock, 1));
        if (!MatchesWorldReader(InputLock, InputLockPrefix, InputLockSuffix, code, read) ||
            !MatchesWorldReader(EnemyFacing, EnemyFacingPrefix, EnemyFacingSuffix, code, read) ||
            !sections.Any(section => section.WritableData && section.Contains(XboxWorldSlot, sizeof(long))))
        {
            log("XBOX_UI the two original Xbox PC field readers could not verify fldWorld.");
            return null;
        }

        var player = ReadType(imageBase, read, sections, PlayerVtable, ".?AVfldPlayer@fld@app@@\0"u8);
        if (player is not { } rtti)
        {
            log("XBOX_UI the original Xbox PC player RTTI could not be verified.");
            return null;
        }

        var root = MatchGlobal(RootSlot, RootVtable, ".?AVfldScene_Root@fld@app@@\0"u8);
        log($"XBOX_UI world=+0x{XboxWorldSlot:X} code={code.Name} descriptor={rtti.Type.Name} " +
            $"locator={rtti.Locator.Name} table={rtti.Table.Name} root={FormatSlot(root)}");
        return new(sections, code, rtti.Type, rtti.Locator, rtti.Table, rtti.TypeInfo, root);

        int MatchGlobal(int slot, int table, ReadOnlySpan<byte> type)
        {
            if (!sections.Any(section => section.WritableData && section.Contains(slot, sizeof(long))))
                return 0;
            var actual = ReadType(imageBase, read, sections, table, type);
            return actual is { } known && known.TypeInfo == rtti.TypeInfo ? slot : 0;
        }
    }

    private static string FormatSlot(int rva) => rva != 0 ? $"+0x{rva:X}" : "unverified";

    internal static long ReadTypeInfo(long imageBase, ReadImage read, List<Section> sections, int tableRva,
        ReadOnlySpan<byte> expected) => ReadType(imageBase, read, sections, tableRva, expected)?.TypeInfo ?? 0;

    private static bool MatchesWorldReader(int rva, ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> suffix,
        Section code, ReadImage read)
    {
        var displacement = prefix.Length;
        var next = displacement + sizeof(int);
        Span<byte> actual = stackalloc byte[next + suffix.Length];
        return code.ReadableCode && code.Contains(rva, actual.Length) && read(rva, actual) &&
            actual.StartsWith(prefix) && actual[next..].SequenceEqual(suffix) &&
            (long)rva + next + BinaryPrimitives.ReadInt32LittleEndian(actual[displacement..]) == XboxWorldSlot;
    }

    private static Rtti? ReadType(long imageBase, ReadImage read, List<Section> sections, int tableRva,
        ReadOnlySpan<byte> expected)
    {
        var table = sections.Find(section => section.ReadableData && !section.WritableData &&
            section.Contains(tableRva - 8, 16));
        Span<byte> pointer = stackalloc byte[sizeof(long)];
        if (table.Length == 0 || !read(tableRva - 8, pointer))
            return null;
        var locatorRva = BinaryPrimitives.ReadInt64LittleEndian(pointer) - imageBase;
        if (locatorRva < 0 || locatorRva >= XboxImageSize || (locatorRva & 3) != 0)
            return null;
        Span<byte> locator = stackalloc byte[24];
        var metadata = sections.Find(section => section.ReadableData && !section.WritableData &&
            section.Contains((int)locatorRva, 24));
        if (metadata.Length == 0 || !read((int)locatorRva, locator) ||
            BinaryPrimitives.ReadInt32LittleEndian(locator) != 1 ||
            BinaryPrimitives.ReadInt64LittleEndian(locator[4..]) != 0 ||
            BinaryPrimitives.ReadInt32LittleEndian(locator[20..]) != locatorRva)
            return null;

        var descriptorRva = BinaryPrimitives.ReadInt32LittleEndian(locator[12..]);
        var hierarchyRva = BinaryPrimitives.ReadInt32LittleEndian(locator[16..]);
        if ((descriptorRva & 7) != 0 ||
            !sections.Any(section => section.ReadableData && section.Contains(hierarchyRva, 16)))
            return null;
        var descriptorSize = 16 + expected.Length;
        Span<byte> descriptor = stackalloc byte[descriptorSize];
        var descriptorSection = sections.Find(section => section.ReadableData &&
            section.Contains(descriptorRva, descriptorSize));
        if (descriptorSection.Length == 0 || !read(descriptorRva, descriptor) || !descriptor[16..].SequenceEqual(expected))
            return null;
        var typeInfo = BinaryPrimitives.ReadInt64LittleEndian(descriptor);
        return typeInfo is >= 0x10000 and < 0x800000000000L && (typeInfo & 7) == 0
            ? new(table, metadata, descriptorSection, typeInfo) : null;
    }
}
