using System.Buffers.Binary;
using System.Text;

namespace Metaphor.FieldCombat;

internal delegate bool ReadImage(int rva, Span<byte> destination);

internal static class LoadedImage
{
    internal const int XboxImageSize = 0x14B7A000;
    internal const int XboxWorldSlot = 0x3119FF0;

    // Both gameplay readers resolve fldWorld. The only variable bytes are the RIP displacements.
    internal static readonly byte[] InputLockPrefix = Convert.FromHexString("488B05");
    internal static readonly byte[] InputLockSuffix = Convert.FromHexString("488B4820488B0183B8CC340000000F97C0C3");
    internal static readonly byte[] EnemyFacingPrefix = Convert.FromHexString("4883EC28488B05");
    internal static readonly byte[] EnemyFacingSuffix = Convert.FromHexString(
        "488B5020488B42184C8B42204C8B0A493BC0741590488B10398AF8090000740B4883C008493BC075EC33D2C5F8108280000000");

    internal static bool TryReadSections(ReadImage read, int imageSize, out List<Section> sections)
    {
        sections = [];
        Span<byte> dos = stackalloc byte[64];
        if (!read(0, dos) || !dos[..2].SequenceEqual("MZ"u8))
            return false;
        var peRva = BinaryPrimitives.ReadInt32LittleEndian(dos[0x3C..]);
        Span<byte> pe = stackalloc byte[88]; // Signature, COFF header and optional header through SizeOfHeaders.
        if (peRva < dos.Length || peRva > imageSize - pe.Length || !read(peRva, pe) ||
            !pe[..4].SequenceEqual("PE\0\0"u8) || BinaryPrimitives.ReadUInt16LittleEndian(pe[4..]) != 0x8664 ||
            BinaryPrimitives.ReadUInt16LittleEndian(pe[24..]) != 0x20B ||
            BinaryPrimitives.ReadUInt32LittleEndian(pe[80..]) != imageSize)
            return false;

        var count = BinaryPrimitives.ReadUInt16LittleEndian(pe[6..]);
        var optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(pe[20..]);
        if (count is 0 or > 96 || optionalSize < pe.Length - 24)
            return false;
        var tableRva = (long)peRva + 24 + optionalSize;
        Span<byte> table = stackalloc byte[count * 40];
        var headersSize = BinaryPrimitives.ReadUInt32LittleEndian(pe[84..]);
        if (headersSize > imageSize || tableRva + table.Length > headersSize || !read((int)tableRva, table))
            return false;

        for (var i = 0; i < count; i++)
        {
            var header = table.Slice(i * 40, 40);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
            var rva = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
            if (size == 0)
                continue;
            if (rva < headersSize || (long)rva + size > imageSize)
                return false;
            var name = Encoding.ASCII.GetString(header[..8]).TrimEnd('\0');
            sections.Add(new(name, (int)rva, (int)size, BinaryPrimitives.ReadUInt32LittleEndian(header[36..])));
        }
        sections.Sort((left, right) => left.Rva.CompareTo(right.Rva));
        for (var i = 1; i < sections.Count; i++)
            if (sections[i].Rva < sections[i - 1].End)
                return false;
        return true;
    }

    internal readonly record struct Section(string Name, int Rva, int Length, uint Flags)
    {
        private const uint Discardable = 0x02000000;
        private const uint Execute = 0x20000000;
        private const uint Read = 0x40000000;
        private const uint Write = 0x80000000;

        internal int End => Rva + Length;
        internal bool ReadableCode => (Flags & (Read | Execute | Write | Discardable)) == (Read | Execute);
        internal bool ReadableData => (Flags & (Read | Execute | Discardable)) == Read;
        internal bool WritableData => ReadableData && (Flags & Write) != 0;
        internal bool Contains(int rva, int count) => rva >= Rva && rva <= End - count;
    }
}
