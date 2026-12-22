using System.Buffers.Binary;
using System.Text;
using Xunit;

namespace Metaphor.FieldCombat.Tests;

public sealed class BaselineTests
{
    [Theory]
    [InlineData(0x140000000L, 0x3119E48)]
    [InlineData(0x173400000L, 0x3119E48)]
    [InlineData(0x140000000L, 0x400040)]
    public void ResolvesIndependentRipReferencesAndRelocatedEnemyTable(long imageBase, int world)
    {
        var image = new XboxImage(imageBase, world);
        var state = image.Resolve();
        Assert.True(state.Active, string.Join(Environment.NewLine, image.Log));
        Assert.Equal(imageBase + world, state.World);
        Assert.Contains(image.Log, line => line.Contains("input lock matches=1, enemy facing matches=1"));
    }

    [Theory]
    [InlineData(0x65D872)]
    [InlineData(0x65DAB4)]
    [InlineData(0x65DAD7)]
    [InlineData(0x65DB68)]
    [InlineData(0x65DB74)]
    [InlineData(0x65DB87)]
    [InlineData(0x65DB8C)]
    [InlineData(0x65DBA2)]
    [InlineData(0x65DBCA)]
    public void RejectsEveryChangedOriginalCodeWindow(int rva)
    {
        var image = new XboxImage();
        image.SetCode(rva, [0xCC]);
        Assert.Equal((false, 0L), image.Resolve());
        Assert.Contains(image.Log, line => line.Contains("Original field instructions differ"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AllowsTheOtherHookButNeverInstallsOnAnAlreadyHookedSite(bool personalDamage)
    {
        var image = new XboxImage();
        var ownSite = personalDamage ? Baseline.PersonalDamage : Baseline.Gauge;
        var otherSite = personalDamage ? Baseline.Gauge : Baseline.PersonalDamage;
        var jump = new byte[otherSite.Length];
        jump.AsSpan().Fill(0x90);
        jump[0] = 0xE9;
        BinaryPrimitives.WriteInt32LittleEndian(jump.AsSpan(1), 0x100000);
        image.SetCode(otherSite.Rva, jump);

        Assert.True(image.Resolve(ownSite).Active);
        Assert.Contains(image.Log, line => line.Contains("other field hook site"));
        Assert.False(image.Resolve(otherSite).Active);
        image.SetCode(otherSite.Rva + otherSite.Length, [0xCC]);
        Assert.False(image.Resolve(ownSite).Active);
    }

    [Fact]
    public void RejectsADamageJumpThatLacksItsNopOrTargetsItsOwnWindow()
    {
        var image = new XboxImage();
        image.SetCode(Baseline.PersonalDamage.Rva, [0xE9, 0x00, 0x00, 0x10, 0x00, 0xCC]);
        Assert.False(image.Resolve().Active);
        image.SetCode(Baseline.PersonalDamage.Rva, [0xE9, 0x00, 0x00, 0x00, 0x00, 0x90]);
        Assert.False(image.Resolve().Active);
    }

    [Theory]
    [InlineData(0x140000000L)]
    [InlineData(0x173400000L)]
    public void AcceptsTheObservedCompanionDispatchWithTheTwoOtherHooksInstalled(long imageBase)
    {
        var image = new XboxImage(imageBase, world: XboxImage.ObservedWorld);
        foreach (var site in new[] { Baseline.Gauge, Baseline.PersonalDamage })
        {
            var jump = Enumerable.Repeat((byte)0x90, site.Length).ToArray();
            jump[0] = 0xE9;
            BinaryPrimitives.WriteInt32LittleEndian(jump.AsSpan(1), 0x100000);
            image.SetCode(site.Rva, jump);
        }

        Assert.Equal((true, imageBase + XboxImage.ObservedWorld), image.Resolve(Baseline.CompanionDamage));
        Assert.Contains(image.Log, line => line.Contains("member vtable +0x19B10A8"));
    }

    [Theory]
    [InlineData(0x65D7F1)] // The virtual dispatch to the field handler.
    [InlineData(0x65D87A)] // The condition of the original early branch.
    [InlineData(0x65E669)] // The matching early-exit frame restore.
    public void RejectsModifiedCompanionDispatchOrExit(int rva)
    {
        var image = new XboxImage(world: XboxImage.ObservedWorld);
        image.SetCode(rva, [0xCC]);
        Assert.False(image.Resolve(Baseline.CompanionDamage).Active);
    }

    [Theory]
    [InlineData(Baseline.EnemyVtableRva + 0x1D0)]
    [InlineData(Baseline.MemberVtableRva - 8)]
    [InlineData(XboxImage.MemberLocatorRva + 20)]
    [InlineData(XboxImage.MemberTypeRva + 16)]
    public void RejectsIncorrectCompanionClassMetadataOrEnemyMethod(int rva)
    {
        var image = new XboxImage(world: XboxImage.ObservedWorld);
        image.DataAt(rva)[0] ^= 0xFF;
        Assert.False(image.Resolve(Baseline.CompanionDamage).Active);
    }

    [Fact]
    public void TheRosterHookRequiresTheWorldSlotObservedWithTheCompanion()
    {
        var image = new XboxImage();
        Assert.True(image.Resolve().Active);
        Assert.False(image.Resolve(Baseline.CompanionDamage).Active);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x14B79000)]
    public void RejectsOtherImageSizesWithoutReadingMemory(int size)
    {
        Assert.False(Baseline.TryResolve(Baseline.Gauge, size, XboxImage.DefaultBase, Unreadable, _ => { }, out var world));
        Assert.Equal(0, world);

        static bool Unreadable(int _, Span<byte> __) => throw new InvalidOperationException("Unexpected module read");
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-4096L)]
    [InlineData(0x140000001L)]
    [InlineData(long.MaxValue - 4095)]
    public void RejectsInvalidModuleBasesWithoutReadingMemory(long moduleBase)
    {
        Assert.False(Baseline.TryResolve(Baseline.Gauge, Baseline.XboxImageSize, moduleBase, Unreadable, _ => { }, out var world));
        Assert.Equal(0, world);

        static bool Unreadable(int _, Span<byte> __) => throw new InvalidOperationException("Unexpected module read");
    }

    [Theory]
    [InlineData(0, 0x00)]       // DOS signature
    [InlineData(0x84, 0x4C)]    // AMD64 COFF machine
    [InlineData(0x99, 0x01)]    // PE32 optional header instead of PE32+
    [InlineData(0xD0, 0x01)]    // SizeOfImage in the optional header
    [InlineData(0x94, 0x10)]    // Optional header size shorter than SizeOfImage
    [InlineData(0x86, 0x61)]    // More sections than the Windows PE loader supports
    public void RejectsMalformedLoadedHeaders(int offset, byte value)
    {
        var image = new XboxImage();
        image.Headers[offset] = value;
        Assert.Equal((false, 0L), image.Resolve());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0x30)]
    [InlineData(0x14B7A000 - 87)]
    [InlineData(int.MaxValue)]
    public void RejectsInvalidPeHeaderOffsets(int offset)
    {
        var image = new XboxImage();
        BinaryPrimitives.WriteInt32LittleEndian(image.Headers.AsSpan(0x3C), offset);
        Assert.Equal((false, 0L), image.Resolve());
    }

    [Theory]
    [InlineData(0x188)]
    [InlineData(0x200)]
    [InlineData(0x14B7A001)]
    public void RejectsSectionTablesOutsideTheDeclaredHeaders(int headerSize)
    {
        var image = new XboxImage();
        BinaryPrimitives.WriteInt32LittleEndian(image.Headers.AsSpan(0xD4), headerSize);
        Assert.Equal((false, 0L), image.Resolve());
    }

    [Theory]
    [InlineData(XboxImage.CodeRva + 0x100, 0x1000)] // Overlap with executable region.
    [InlineData(0x200, 0x1000)] // Overlap with the PE headers.
    [InlineData(0x14B79FFF, 2)] // Extends one byte beyond the image.
    [InlineData(0x3119000, int.MaxValue)] // An impossibly large mapping.
    public void RejectsContradictorySectionRanges(int start, int size)
    {
        var image = new XboxImage();
        image.WriteSection(2, ".data", start, size, 0xC0000040);
        Assert.Equal((false, 0L), image.Resolve());
    }

    [Theory]
    [InlineData(0, 0xE0000020U)] // Writable executable field code.
    [InlineData(0, 0x20000020U)] // Execute-only field code.
    [InlineData(0, 0x62000020U)] // Discardable field code.
    [InlineData(1, 0x60000020U)] // Vtable in executable data.
    [InlineData(2, 0x80000040U)] // Writable slot in unreadable data.
    [InlineData(2, 0xC2000040U)] // Discardable data slot.
    public void EnforcesTheSectionPermissionsForEachAddress(int section, uint flags)
    {
        var image = new XboxImage();
        BinaryPrimitives.WriteUInt32LittleEndian(image.Headers.AsSpan(0x188 + section * 40 + 36), flags);
        Assert.Equal((false, 0L), image.Resolve());
    }

    [Fact]
    public void RejectsMissingAndDuplicateFieldPlayerReaders()
    {
        var missing = new XboxImage();
        missing.SetCode(XboxImage.InputLock, [0x90]);
        Assert.False(missing.Resolve().Active);
        Assert.Contains(missing.Log, line => line.Contains("input lock matches=0"));

        var duplicate = new XboxImage();
        duplicate.WriteInputLock(XboxImage.InputLock + 0x100, XboxImage.DefaultWorld);
        Assert.False(duplicate.Resolve().Active);
        Assert.Contains(duplicate.Log, line => line.Contains("input lock matches=2"));
    }

    [Theory]
    [InlineData(-24)]
    [InlineData(-7)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void CountsAReaderOnceAtABlockBoundary(int offsetFromBoundary)
    {
        var image = new XboxImage();
        image.SetCode(XboxImage.InputLock, [0x90]);
        image.WriteInputLock(XboxImage.CodeRva + Baseline.ScanBlockSize + offsetFromBoundary, XboxImage.DefaultWorld);
        Assert.True(image.Resolve().Active, string.Join(Environment.NewLine, image.Log));
        Assert.Contains(image.Log, line => line.Contains("input lock matches=1, enemy facing matches=1"));
    }

    [Fact]
    public void SupportsReadersInSeparateOrdinaryCodeSections()
    {
        var image = new XboxImage();
        image.SetCode(XboxImage.InputLock, [0x90]);
        image.WriteInputLock(XboxImage.OtherCodeRva + 0x30, XboxImage.DefaultWorld);
        Assert.True(image.Resolve().Active, string.Join(Environment.NewLine, image.Log));
    }

    [Fact]
    public void RejectsAnotherMatchInADifferentSectionEvenForTheSameSlot()
    {
        var image = new XboxImage();
        image.WriteInputLock(XboxImage.OtherCodeRva + 0x30, XboxImage.DefaultWorld);
        Assert.False(image.Resolve().Active);
        Assert.Contains(image.Log, line => line.Contains("input lock matches=2"));
    }

    [Fact]
    public void ChecksOriginalInstructionsBeforeScanningCodeBlocks()
    {
        var image = new XboxImage();
        image.SetCode(Baseline.Gauge.Rva, [0xE9]);
        Assert.False(image.Resolve().Active);
        Assert.Equal(0, image.ScanReads);
    }

    [Theory]
    [InlineData(0x3119E50, false)] // Two readers found different slots.
    [InlineData(0x3119E49, true)]  // Unaligned slot.
    [InlineData(0x641000, true)]   // Executable section.
    [InlineData(0x19B0A78, true)]  // Read-only section.
    [InlineData(0x14B7A000, true)] // Off the end of the image.
    public void RejectsUnreliableWorldSlots(int candidate, bool rewriteBoth)
    {
        var image = new XboxImage();
        image.WriteInputLock(XboxImage.InputLock, candidate);
        if (rewriteBoth)
            image.WriteEnemyFacing(candidate);
        Assert.Equal((false, 0L), image.Resolve());
    }

    [Theory]
    [InlineData(0, 0x140662381L)]
    [InlineData(8, 0x140662380L)]
    [InlineData(8, 0x1500000000L)]
    [InlineData(8, long.MinValue)]
    public void RejectsUnrecognizedEnemyHpMethods(int slotOffset, long pointer)
    {
        var image = new XboxImage();
        BinaryPrimitives.WriteInt64LittleEndian(image.HpSlots[slotOffset..], pointer);
        Assert.Equal((false, 0L), image.Resolve());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(XboxImage.CodeRva)]
    [InlineData(XboxImage.CodeRva + Baseline.ScanBlockSize)]
    [InlineData(XboxImage.OtherCodeRva)]
    [InlineData(Baseline.EnemyVtableRva + 0x68)]
    public void LeavesTheGameInactiveWhenAMemoryReadFails(int inaccessible)
    {
        var image = new XboxImage { Inaccessible = inaccessible };
        Assert.Equal((false, 0L), image.Resolve());
    }

    [Fact]
    public void RechecksTheActualHookBytesAfterTheBaseline()
    {
        var image = new XboxImage();
        Assert.True(image.Resolve().Active);
        Assert.True(Baseline.Gauge.HasOriginal(image.Read));
        image.SetCode(Baseline.Gauge.Rva, [0xE9]);
        Assert.False(Baseline.Gauge.HasOriginal(image.Read));
    }

    [Fact]
    public void RechecksTheOriginalInstructionsImmediatelyAfterTheDisplacedBytes()
    {
        var image = new XboxImage();
        Assert.True(image.Resolve().Active);
        image.SetCode(Baseline.Gauge.Rva + Baseline.Gauge.Length, [0xCC]);
        Assert.False(Baseline.Gauge.HasOriginal(image.Read));
    }

    internal sealed class XboxImage
    {
        internal const long DefaultBase = 0x140000000L;
        internal const int DefaultWorld = 0x3119E48;
        internal const int ObservedWorld = 0x3119FF0;
        internal const int MemberLocatorRva = 0x19B5000;
        internal const int MemberTypeRva = 0x19B5100;
        internal const int CodeRva = 0x640000;
        internal const int OtherCodeRva = 0x700000;
        internal const int InputLock = 0x642000;
        private const int EnemyFacing = 0x643000;
        private const int ReadOnlyDataRva = 0x19B0000;
        private readonly long imageBase;
        private readonly byte[] code = new byte[0x30000];
        private readonly byte[] otherCode = new byte[0x12000];
        private readonly byte[] readOnlyData = new byte[0x10000];

        internal byte[] Headers { get; } = new byte[0x300];
        internal Span<byte> HpSlots => DataAt(Baseline.EnemyVtableRva + 0x68)[..16];
        internal List<string> Log { get; } = [];
        internal int Inaccessible { get; init; } = -1;
        internal int ScanReads { get; private set; }

        internal XboxImage(long imageBase = DefaultBase, int world = DefaultWorld)
        {
            this.imageBase = imageBase;
            "MZ"u8.CopyTo(Headers);
            BinaryPrimitives.WriteInt32LittleEndian(Headers.AsSpan(0x3C), 0x80);
            "PE\0\0"u8.CopyTo(Headers.AsSpan(0x80));
            BinaryPrimitives.WriteUInt16LittleEndian(Headers.AsSpan(0x84), 0x8664);
            BinaryPrimitives.WriteUInt16LittleEndian(Headers.AsSpan(0x86), 5);
            BinaryPrimitives.WriteUInt16LittleEndian(Headers.AsSpan(0x94), 0xF0);
            BinaryPrimitives.WriteUInt16LittleEndian(Headers.AsSpan(0x98), 0x20B);
            BinaryPrimitives.WriteInt32LittleEndian(Headers.AsSpan(0xD0), 0x14B7A000);
            BinaryPrimitives.WriteInt32LittleEndian(Headers.AsSpan(0xD4), Headers.Length);
            WriteSection(0, ".ecode", CodeRva, code.Length, 0x60000020);
            WriteSection(1, ".rdata", ReadOnlyDataRva, readOnlyData.Length, 0x40000040);
            WriteSection(2, ".data", 0x3119000, 0x1000, 0xC0000040);
            WriteSection(3, ".globals", 0x400000, 0x1000, 0xC0000040);
            WriteSection(4, ".text", OtherCodeRva, otherCode.Length, 0x60000020);

            // Byte windows from the Xbox PC capture, including the live jump displacement.
            SetCode(0x65D7E5, Convert.FromHexString("488B07448BCE488BD3488BCFFF90D0010000"));
            SetCode(0x65D872, Convert.FromHexString("83BA080A0000000F85EA0D00008B8268310000FFC883F8010F87D90D0000"));
            SetCode(0x65DAB4, Convert.FromHexString("2BC28987E03600004533C0448987E4360000"));
            SetCode(0x65DAD4, Convert.FromHexString("85C07F30C6442432014488642430"));
            SetCode(0x65DB68, Convert.FromHexString("8B9D00010000"));
            SetCode(0x65DB74, Convert.FromHexString("03D8EB068B9D00010000"));
            SetCode(0x65DB87, Convert.FromHexString("3BC30F42D8899D00010000488B07488BCFFF50708BCB3BC30F42C8"));
            SetCode(0x65DBA2, Convert.FromHexString("2BC1488B0F4C8B41688BD0488BCF41FFD0488B07488BCFFF507085C00F94C0"));
            SetCode(0x65DBCA, Convert.FromHexString("4084F67410"));
            SetCode(0x65E669, Convert.FromHexString("4C8D9C24B0010000498B5B40"));

            WriteInputLock(InputLock, world);
            WriteEnemyFacing(world);
            BinaryPrimitives.WriteInt64LittleEndian(HpSlots, imageBase + 0x662380);
            BinaryPrimitives.WriteInt64LittleEndian(HpSlots[8..], imageBase + 0x645180);
            BinaryPrimitives.WriteInt64LittleEndian(DataAt(Baseline.EnemyVtableRva + 0x1D0), imageBase + 0x65D810);
            BinaryPrimitives.WriteInt64LittleEndian(DataAt(Baseline.MemberVtableRva - 8), imageBase + MemberLocatorRva);
            BinaryPrimitives.WriteUInt32LittleEndian(DataAt(MemberLocatorRva), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(DataAt(MemberLocatorRva + 12), MemberTypeRva);
            BinaryPrimitives.WriteUInt32LittleEndian(DataAt(MemberLocatorRva + 20), MemberLocatorRva);
            ".?AVfldMember@fld@app@@\0"u8.CopyTo(DataAt(MemberTypeRva + 16));
        }

        internal (bool Active, long World) Resolve(HookSite? site = null)
        {
            var supported = Baseline.TryResolve(site ?? Baseline.Gauge, 0x14B7A000, imageBase, Read, Log.Add, out var slot);
            return (supported, slot);
        }

        internal void WriteInputLock(int rva, int world) => WriteRipReference(rva, world, "488B05",
            "488B4820488B0183B8CC340000000F97C0C3");

        internal void WriteEnemyFacing(int world) => WriteRipReference(EnemyFacing, world, "4883EC28488B05",
            "488B5020488B42184C8B42204C8B0A493BC0741590488B10398AF8090000740B4883C008493BC075EC33D2C5F8108280000000");

        internal void SetCode(int rva, ReadOnlySpan<byte> bytes) => bytes.CopyTo(CodeAt(rva));

        internal Span<byte> DataAt(int rva) => readOnlyData.AsSpan(rva - ReadOnlyDataRva);

        private Span<byte> CodeAt(int rva) => rva >= OtherCodeRva ? otherCode.AsSpan(rva - OtherCodeRva) : code.AsSpan(rva - CodeRva);

        private void WriteRipReference(int rva, int world, string prefix, string suffix)
        {
            var bytes = Convert.FromHexString(prefix);
            SetCode(rva, bytes);
            var dispRva = rva + bytes.Length;
            BinaryPrimitives.WriteInt32LittleEndian(CodeAt(dispRva), world - (dispRva + 4));
            SetCode(dispRva + 4, Convert.FromHexString(suffix));
        }

        internal void WriteSection(int index, string name, int rva, int size, uint flags)
        {
            var header = Headers.AsSpan(0x188 + index * 40, 40);
            header.Clear();
            Encoding.ASCII.GetBytes(name, header);
            BinaryPrimitives.WriteInt32LittleEndian(header[8..], size);
            BinaryPrimitives.WriteInt32LittleEndian(header[12..], rva);
            BinaryPrimitives.WriteUInt32LittleEndian(header[36..], flags);
        }

        internal bool Read(int rva, Span<byte> bytes)
        {
            if (bytes.Length >= Baseline.ScanBlockSize)
                ScanReads++;
            if (rva == Inaccessible)
                return false;
            if (rva >= 0 && rva <= Headers.Length - bytes.Length)
                Headers.AsSpan(rva, bytes.Length).CopyTo(bytes);
            else if (rva >= CodeRva && rva - CodeRva <= code.Length - bytes.Length)
                code.AsSpan(rva - CodeRva, bytes.Length).CopyTo(bytes);
            else if (rva >= OtherCodeRva && rva - OtherCodeRva <= otherCode.Length - bytes.Length)
                otherCode.AsSpan(rva - OtherCodeRva, bytes.Length).CopyTo(bytes);
            else if (rva >= ReadOnlyDataRva && rva - ReadOnlyDataRva <= readOnlyData.Length - bytes.Length)
                DataAt(rva)[..bytes.Length].CopyTo(bytes);
            else
                return false;
            return true;
        }
    }
}
