using System.Buffers.Binary;
using System.Text;
using static Metaphor.FieldCombat.LoadedImage;

namespace Metaphor.FieldCombat;

internal sealed record UiDrawSlot(int Rva, long Original, byte[] OriginalCode, string Type);

internal sealed class UiRenderBaseline(long imageBase, ReadImage read, XboxUiLayout layout, Action<string> log)
{
    private const int Block = 64 * 1024;
    private const int MaxTypeName = 512;
    private const int MaxSlots = 16;
    private const int LocatorSize = 24;
    private const int TableSize = 6 * sizeof(long);
    private static ReadOnlySpan<byte> TypePrefix => ".?AV?$_Func_impl"u8;
    internal static readonly HookSite PartOpacity = new(0x15A7F21, 8,
        "8B45B00FBF4C242489456C8B442434894570", "UiPartOpacity.asm", "native UI part opacity ready.");

    // The animation evaluator selects the cell and decodes the opacity word. All three native
    // sprite setter paths read that word, including parts with no registered draw callback.
    private static readonly (int Rva, string Bytes)[] PartOpacityChecks =
    [
        (0x15A7ABC, "498B4650498B7E084C8B6848488B7F08"),
        (0x15A7AF4, "48631C8133C0488D4D6048898528010000488985300100004803DF4889853801000048898540010000"),
        (0x15A7B4D, "488BC8488945D048C1E00541BA020000004803C6488945104C8D04C949C1E0044863004D03C74803C74889453048894560"),
        (0x15A7B9D, "83E10874060FB7530AEB05410FB7500E85C9440FBFE2BB040000004489642434"),
        (0x15A7D07, "0FBAE61073090FB7034883C302EB05410FB740106689442424"),
        (0x15A804C, "0FB6D1498BCF0F118528010000410F104424180F1185380100000FBF400C898548010000498B07FF5008"),
        (0x15A80A2, "488B5530498BCFE8627EFFFF0FBF542424498BCF85C07407C685B000000000498B07FF5008"),
        (0x15A8300, "498B070FB6D1498BCFFF5008"),
    ];

    internal bool VerifyPartOpacity()
    {
        if (!IsOrdinaryCode(PartOpacity.Rva, PartOpacity.Original.Length) || !PartOpacity.HasOriginal(read))
            return false;
        Span<byte> window = stackalloc byte[PartOpacityChecks.Max(check => check.Bytes.Length / 2)];
        foreach (var (rva, bytes) in PartOpacityChecks)
        {
            var expected = Convert.FromHexString(bytes);
            var actual = window[..expected.Length];
            if (!IsOrdinaryCode(rva, actual.Length) || !read(rva, actual) || !actual.SequenceEqual(expected))
            {
                log($"VISUAL native sprite instructions differ at +0x{rva:X}");
                return false;
            }
        }
        return true;
    }

    internal bool IsData(long rva, int size) =>
        rva >= 0 && rva <= XboxImageSize - size &&
        layout.Sections.Any(section => section.ReadableData && section.Contains((int)rva, size));

    internal IReadOnlyList<UiDrawSlot> FindDrawSlots()
    {
        var types = new Dictionary<int, string>();
        var reportedTypes = 0;
        if (!Scan(layout.TypeDescriptors, MaxTypeName, (bytes, rva, starts) =>
        {
            Span<byte> typeInfo = stackalloc byte[sizeof(long)];
            for (var offset = 0; offset < starts;)
            {
                var found = bytes[offset..].IndexOf(TypePrefix);
                if (found < 0 || offset + found >= starts)
                    break;
                var position = offset + found;
                offset = position + TypePrefix.Length;
                var nameBytes = bytes.Slice(position, Math.Min(MaxTypeName, bytes.Length - position));
                var end = nameBytes.IndexOf((byte)0);
                var descriptor = rva + position - 16;
                if (end < 0 || (descriptor & 7) != 0 || !layout.TypeDescriptors.Contains(descriptor, end + 17) ||
                    !read(descriptor, typeInfo) || BinaryPrimitives.ReadInt64LittleEndian(typeInfo) != layout.TypeInfo)
                    continue;
                var name = Encoding.ASCII.GetString(nameBytes[..end]);
                if (name.Contains("SSAppRenderArg", StringComparison.Ordinal) && reportedTypes++ < 10)
                    log($"VISUAL draw-type +0x{rva + position - 16:X} {name}");
                if (IsDrawType(name))
                    types.TryAdd(descriptor, name);
            }
        }))
            return [];

        var locators = new Dictionary<long, string>();
        if (types.Count != 0 &&
            !Scan(layout.Locators, LocatorSize - 1, (bytes, rva, starts) =>
            {
                for (var i = (-rva & 3); i < starts && i <= bytes.Length - LocatorSize; i += 4)
                {
                    var candidate = bytes[i..];
                    if (types.TryGetValue(BinaryPrimitives.ReadInt32LittleEndian(candidate[12..]), out var name) &&
                        BinaryPrimitives.ReadInt32LittleEndian(candidate) == 1 &&
                        BinaryPrimitives.ReadInt64LittleEndian(candidate[4..]) == 0 &&
                        BinaryPrimitives.ReadInt32LittleEndian(candidate[20..]) == rva + i &&
                        IsData(BinaryPrimitives.ReadInt32LittleEndian(candidate[16..]), 16))
                        locators.TryAdd(imageBase + rva + i, name);
                }
            }))
            return [];

        var slots = new List<UiDrawSlot>();
        if (locators.Count != 0 &&
            !Scan(layout.Tables, TableSize + 7, (bytes, rva, starts) =>
            {
                for (var i = (-rva & 7); i < starts && i <= bytes.Length - TableSize - 8; i += 8)
                {
                    if (!locators.TryGetValue(BinaryPrimitives.ReadInt64LittleEndian(bytes[i..]), out var type))
                        continue;
                    var table = bytes.Slice(i + 8, TableSize);
                    if (!IsFunctionTable(table))
                        continue;
                    // MSVC _Func_base slots are _Copy, _Move, _Do_call, _Target_type, _Delete_this and _Get.
                    var target = BinaryPrimitives.ReadInt64LittleEndian(table[16..]);
                    var codeRva = target - imageBase;
                    var original = new byte[16];
                    if (!IsOrdinaryCode(codeRva, original.Length) || !read((int)codeRva, original) ||
                        !IsOriginalEntry(codeRva, original))
                        continue;
                    slots.Add(new(rva + i + 24, target, original, type));
                }
            }))
            return [];

        log($"VISUAL renderer types={types.Count} locators={locators.Count} callbacks={slots.Count}");
        return slots.Count <= MaxSlots ? slots : [];
    }

    private bool IsOriginalEntry(long rva, ReadOnlySpan<byte> original) => original[0] switch
    {
        // An STL forwarding thunk is safe to call through when it still leads to ordinary game code.
        0xE9 => IsOrdinaryCode(rva + 5 + BinaryPrimitives.ReadInt32LittleEndian(original[1..]), 1),
        0xEB => IsOrdinaryCode(rva + 2 + (sbyte)original[1], 1),
        0x00 or 0xCC => false,
        0xFF when original[1] == 0x25 => false,
        _ => true,
    };

    private bool IsOrdinaryCode(long rva, int size) =>
        rva >= 0 && rva <= XboxImageSize - size && layout.Code.Contains((int)rva, size);

    internal static bool IsDrawType(string name)
    {
        if (!name.StartsWith(".?AV?$_Func_impl_no_alloc@", StringComparison.Ordinal) &&
            !name.StartsWith(".?AV?$_Func_impl@", StringComparison.Ordinal))
            return false;
        const string structure = "@XPEBDAEBUSSAppRenderArg@";
        const string @class = "@XPEBDAEBVSSAppRenderArg@";
        var index = name.LastIndexOf(structure, StringComparison.Ordinal);
        if (index < 0)
            index = name.LastIndexOf(@class, StringComparison.Ordinal);
        if (index < 0)
            return false;
        var suffix = name.AsSpan(index + structure.Length);
        return ConsumeScope(ref suffix, "ui@") && ConsumeScope(ref suffix, "fw@") &&
            suffix.SequenceEqual("@@std@@");
    }

    private static bool ConsumeScope(ref ReadOnlySpan<char> suffix, ReadOnlySpan<char> literal)
    {
        var length = suffix.StartsWith(literal, StringComparison.Ordinal) ? literal.Length :
            !suffix.IsEmpty && suffix[0] is >= '0' and <= '9' ? 1 : 0;
        suffix = suffix[length..];
        return length != 0;
    }

    private bool IsFunctionTable(ReadOnlySpan<byte> table)
    {
        for (var i = 0; i < TableSize; i += 8)
        {
            var rva = BinaryPrimitives.ReadInt64LittleEndian(table[i..]) - imageBase;
            if (!IsOrdinaryCode(rva, 1))
                return false;
        }
        return true;
    }

    private delegate void VisitBlock(ReadOnlySpan<byte> bytes, int rva, int starts);

    private bool Scan(Section section, int overlap, VisitBlock visit)
    {
        var buffer = new byte[Block + overlap];
        for (var offset = 0; offset < section.Length; offset += Block)
        {
            var part = buffer.AsSpan(0, Math.Min(buffer.Length, section.Length - offset));
            var rva = section.Rva + offset;
            if (!read(rva, part))
            {
                log($"VISUAL could not read {section.Name} at +0x{rva:X}");
                return false;
            }
            visit(part, rva, Math.Min(part.Length, Block));
        }
        return true;
    }
}
