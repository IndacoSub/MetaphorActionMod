using System.Buffers.Binary;
using Metaphor.FieldCombat;
using XboxImage = Metaphor.FieldCombat.Tests.BaselineTests.XboxImage;

namespace Metaphor.FieldCombat.Tests;

internal sealed class XboxMenuImage
{
    private const int CodeStart = 0x570000;
    private const int TablesStart = 0x19AA000;
    private const int GlobalsStart = 0x3119000;
    private readonly XboxImage headers;
    private readonly byte[] code = new byte[0x380000];
    private readonly byte[] tables = new byte[0x10000];
    private readonly byte[] globals = new byte[0x3000];

    internal List<string> Log { get; } = [];
    internal long TypeInfo { get; }
    internal int Unreadable { get; set; } = -1;

    internal XboxMenuImage(long imageBase)
    {
        headers = new(imageBase);
        headers.WriteSection(0, ".reloc", CodeStart, code.Length, 0x60000020);
        headers.WriteSection(1, ".ecode", TablesStart, tables.Length, 0x40000040);
        headers.WriteSection(2, ".xpdata", GlobalsStart, globals.Length, 0xC0000040);
        headers.WriteSection(3, ".rdata", 0x3839000, 0x1000, 0x40000040);
        headers.WriteSection(4, ".idata", 0x3910000, 0x10000, 0xE0000020);
        TypeInfo = imageBase + TablesStart + 0x80;
        WriteWorldReader(0x8E7080, LoadedImage.InputLockPrefix, LoadedImage.InputLockSuffix);
        WriteWorldReader(0x8E6F10, LoadedImage.EnemyFacingPrefix, LoadedImage.EnemyFacingSuffix);
        AddType(0x19B1B18, 0x19AC000, 0x3119200, ".?AVfldPlayer@fld@app@@\0"u8, imageBase);
        AddType(0x19AAEE0, 0x19AC020, 0x3119300, ".?AVfldScene_Root@fld@app@@\0"u8, imageBase);
    }

    private void WriteWorldReader(int rva, ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> suffix)
    {
        SetCode(rva, prefix);
        var displacement = rva + prefix.Length;
        SetRelative(displacement, LoadedImage.XboxWorldSlot);
        SetCode(displacement + 4, suffix);
    }

    internal void AddType(int table, int locator, int descriptor, ReadOnlySpan<byte> name, long imageBase)
    {
        BinaryPrimitives.WriteInt64LittleEndian(DataAt(table - 8), imageBase + locator);
        BinaryPrimitives.WriteInt32LittleEndian(DataAt(locator), 1);
        BinaryPrimitives.WriteInt32LittleEndian(DataAt(locator + 12), descriptor);
        BinaryPrimitives.WriteInt32LittleEndian(DataAt(locator + 16), TablesStart + 0x100);
        BinaryPrimitives.WriteInt32LittleEndian(DataAt(locator + 20), locator);
        BinaryPrimitives.WriteInt64LittleEndian(DataAt(descriptor), TypeInfo);
        name.CopyTo(DataAt(descriptor + 16));
    }

    internal Span<byte> DataAt(int rva) => rva >= GlobalsStart
        ? globals.AsSpan(rva - GlobalsStart) : tables.AsSpan(rva - TablesStart);

    internal void SetCode(int rva, ReadOnlySpan<byte> bytes) => bytes.CopyTo(code.AsSpan(rva - CodeStart));

    internal void SetRelative(int displacement, int target) =>
        BinaryPrimitives.WriteInt32LittleEndian(code.AsSpan(displacement - CodeStart), target - displacement - 4);

    internal bool Read(int rva, Span<byte> bytes)
    {
        if (rva == Unreadable)
            return false;
        if (rva >= CodeStart && rva - CodeStart <= code.Length - bytes.Length)
            code.AsSpan(rva - CodeStart, bytes.Length).CopyTo(bytes);
        else if (rva >= TablesStart && rva - TablesStart <= tables.Length - bytes.Length)
            tables.AsSpan(rva - TablesStart, bytes.Length).CopyTo(bytes);
        else if (rva >= GlobalsStart && rva - GlobalsStart <= globals.Length - bytes.Length)
            globals.AsSpan(rva - GlobalsStart, bytes.Length).CopyTo(bytes);
        else if (rva >= 0 && rva <= headers.Headers.Length - bytes.Length)
            headers.Headers.AsSpan(rva, bytes.Length).CopyTo(bytes);
        else
            return false;
        return true;
    }
}
