using System.Buffers.Binary;
using Reloaded.Hooks.Definitions.Enums;
using static Metaphor.FieldCombat.LoadedImage;

namespace Metaphor.FieldCombat;

internal static class Baseline
{
    internal const int XboxImageSize = LoadedImage.XboxImageSize;
    internal const int EnemyVtableRva = 0x19B0A78;
    internal const int MemberVtableRva = 0x19B10A8;
    internal const int FieldDispatchReturnRva = 0x65D7F7;
    internal const int PlayerNoFieldDamageRva = 0x6816E4;
    internal const int PlayerDamageReactionRva = 0x681808;
    internal const int EncounterArrayVtableRva = 0x19AEFB0;
    internal const int EncounterActionVtableRva = 0x19AF780;
    internal const int ScanBlockSize = 64 * 1024;
    private const int EnemyHpSetterRva = 0x662380;
    private const int FieldDamageRva = 0x65D810;
    private const int FieldRejectionRva = 0x65E669;
    private const int ObservedWorldSlotRva = XboxWorldSlot;
    private const string GaugeCode = "2BC28987E03600004533C0448987E4360000";
    private const string DamageCode = "899D00010000488B07488BCFFF50708BCB3BC30F42C8";
    private const string FieldGuardCode = "83BA080A0000000F85EA0D00008B8268310000FFC883F8010F87D90D0000";
    private static readonly byte[] FieldDispatchCode = Convert.FromHexString("488B07448BCE488BD3488BCFFF90D0010000");
    private static readonly byte[] FieldRejectionCode = Convert.FromHexString("4C8D9C24B0010000498B5B40");

    // Displace complete instructions. The rest of each window is checked but is never overwritten.
    internal static readonly HookSite Gauge = new(0x65DAB4, 8, GaugeCode, "GaugeHook.asm",
        "enemy stun prevention for field hits by the current player.");
    internal static readonly HookSite PersonalDamage = new(0x65DB8C, 6, DamageCode, "DamageHook.asm",
        "field damage cap hook ready.");
    internal static readonly HookSite CompanionDamage = new(0x65D872, 7, FieldGuardCode, "CompanionHook.asm",
        "companion field guard ready.", AsmHookBehaviour.DoNotExecuteOriginal);
    internal static readonly HookSite ForcedEncounter = new(0x6816B8, 5,
        "4584FF75134584F6750E4584E475094584ED750484C0741432DBEB0B", "ForcedEncounterHook.asm",
        "player field ambush decision verified.");
    internal static readonly HookSite EncounterPrecheck = new(0x6816D4, 7,
        "33C9E8551E0300440FB6F04584F6740233ED488B17488BCFFF5270" +
        "4C8B078BCD3BC50F42C82BC1488BCF8BD041FF5068", "EncounterPrecheck.asm",
        "player field ambush precheck trace ready.");

    private static readonly (int Rva, byte[] Bytes)[] EncounterCode =
    [
        // Both unit update passes iterate the current manager's enemy array.
        (0x697216, Convert.FromHexString("488B7320488B7B18483BFE7416488B0FC5F828CE488B01FF50184883C708483BFE75EA")),
        (0x6975F6, Convert.FromHexString("488B7320488B7B18483BFE7416488B0FC5F828CE488B01FF50204883C708483BFE75EA")),
        (0x6815A0, Convert.FromHexString("44894C24205556574881ECB000000083BA080A000000418BE8488BF2488BF9" +
            "0F856504000083BA68310000030F8558040000488B01FF507085C00F844A040000488B0D6188A902")),
        // Verify the state/data guards that run before the category check and the original action after it.
        (0x68161A, Convert.FromHexString("E871A4F2FF84C00F84AD000000488D8F80280000BA41000000E80867F0FF84C00F8594000000" +
            "33C9B301E8E71E0300488BCF440FB6F0E88B38FCFF488B0DEC87A9028BD04881C130020100E8B6DDF0FF440FB6784D" +
            "4584FF751844387868740F83BF18360000027506440FB6FBEB034532FF488BCEE8ACEFFDFF488BCE440FB6E0E800E6FDFF" +
            "83F802488D8E80280000BA35000000410F94C5E88866F0FF")),
        (0x6817CA, Convert.FromHexString("4584F60F851E01000084DB74314889742438488D8F80280000C744243002000000BA41000000" +
            "C5F810442430C5F81187D8540000E80D1EF8FFE9FF0000004584FF742A488D4F10488D542430C5F97F742430")),
        (0x6036F3, Convert.FromHexString("488D4E08488B01488B5010443B71087308FFD24A8D04F0")),
        (0x649590, [0x48, 0x8D, 0x41, 0x10, 0xC3]),
    ];

    private static readonly (int Rva, string Bytes, HookSite? Hook)[] XboxCode =
    [
        (CompanionDamage.Rva, FieldGuardCode, CompanionDamage),
        (Gauge.Rva, GaugeCode, Gauge),
        (0x65DAD4, "85C07F30C6442432014488642430", null),
        (0x65DB68, "8B9D00010000", null),
        (0x65DB74, "03D8EB068B9D00010000", null),
        (0x65DB87, "3BC30F42D8", null),
        (PersonalDamage.Rva, DamageCode, PersonalDamage),
        (0x65DBA2, "2BC1488B0F4C8B41688BD0488BCF41FFD0488B07488BCFFF507085C00F94C0", null),
        (0x65DBCA, "4084F67410", null),
    ];

    internal static bool TryResolve(HookSite site, int imageSize, long moduleBase, ReadImage read, Action<string> log, out long worldSlot)
    {
        worldSlot = 0;
        if (imageSize != XboxImageSize)
            return Reject(log, $"Unsupported Xbox PC image size 0x{imageSize:X}. Expected 0x{XboxImageSize:X}.");
        if (moduleBase <= 0 || (moduleBase & 0xFFF) != 0 || moduleBase > long.MaxValue - imageSize)
            return Reject(log, "The loaded module base is invalid.");

        if (!TryReadSections(read, imageSize, out var sections))
            return Reject(log, "The loaded module did not expose a valid AMD64 PE section table.");

        var codeSection = sections.Find(section => section.ReadableCode && section.Contains(site.Rva, site.Original.Length));
        if (codeSection.Length == 0)
            return Reject(log, "The field hook is outside readable executable code.");

        Span<byte> window = stackalloc byte[32];
        foreach (var (rva, bytes, hook) in XboxCode)
        {
            var expected = Convert.FromHexString(bytes);
            if (!codeSection.Contains(rva, expected.Length))
                return Reject(log, $"Original field instructions at +0x{rva:X} are outside the field code section.");
            var actual = window[..expected.Length];
            if (!read(rva, actual))
                return Reject(log, $"Could not read the field instructions at +0x{rva:X}.");
            if (actual.SequenceEqual(expected))
                log($"CHECK +0x{rva:X} {bytes}");
            else if (hook is not null && hook != site && hook.MatchesRelativeJump(actual))
                log($"CHECK +0x{rva:X} {Convert.ToHexString(actual)} (other field hook site, adjacent code verified)");
            else
                return Reject(log, $"Original field instructions differ at +0x{rva:X}. Expected {bytes}, read {Convert.ToHexString(actual)}.");
        }
        if (site == CompanionDamage && !VerifyCompanionDispatch(moduleBase, codeSection, sections, read, log))
            return false;

        const int hpSlotsSize = 16;
        Span<byte> hpSlots = stackalloc byte[hpSlotsSize];
        var hpSlotsRva = EnemyVtableRva + 0x68;
        if (!sections.Any(section => section.ReadableData && section.Contains(hpSlotsRva, hpSlotsSize)) ||
            !sections.Any(section => section.ReadableCode && section.Contains(EnemyHpSetterRva, 1)) ||
            !read(hpSlotsRva, hpSlots) ||
            BinaryPrimitives.ReadInt64LittleEndian(hpSlots) != moduleBase + EnemyHpSetterRva)
            return Reject(log, "The observed enemy class's HP setter did not match the capture.");
        var getter = BinaryPrimitives.ReadInt64LittleEndian(hpSlots[8..]);
        if (getter < moduleBase || getter >= moduleBase + imageSize || getter == moduleBase + EnemyHpSetterRva ||
            !sections.Any(section => section.ReadableCode && section.Contains((int)(getter - moduleBase), 1)))
            return Reject(log, "The observed enemy class's HP getter is outside the module's executable code.");

        (int Count, long Rva) lockRead = default, facingRead = default;
        var overlap = Math.Max(InputLockPrefix.Length + InputLockSuffix.Length,
            EnemyFacingPrefix.Length + EnemyFacingSuffix.Length) + sizeof(int) - 1;
        var buffer = new byte[ScanBlockSize + overlap];
        foreach (var section in sections)
        {
            // The field readers may occupy either of the normal code sections rather than one contiguous region.
            if (!section.ReadableCode || (section != codeSection && section.Name is not (".text" or ".ecode")))
                continue;

            for (var offset = 0; offset < section.Length; offset += ScanBlockSize)
            {
                var rva = section.Rva + offset;
                var starts = Math.Min(ScanBlockSize, section.Length - offset);
                var block = buffer.AsSpan(0, Math.Min(buffer.Length, section.Length - offset));
                if (!read(rva, block))
                    return Reject(log, $"Could not scan the field code in {section.Name} at +0x{rva:X}.");
                AddRipLoads(block, rva, starts, InputLockPrefix, InputLockSuffix, ref lockRead);
                AddRipLoads(block, rva, starts, EnemyFacingPrefix, EnemyFacingSuffix, ref facingRead);
            }
        }
        log($"Field world signatures: input lock matches={lockRead.Count}, enemy facing matches={facingRead.Count}.");
        if (lockRead.Count != 1 || facingRead.Count != 1 || lockRead.Rva != facingRead.Rva ||
            lockRead.Rva < 0 || lockRead.Rva >= imageSize || (lockRead.Rva & 7) != 0 ||
            !sections.Any(section => section.WritableData && section.Contains((int)lockRead.Rva, 8)))
            return Reject(log, "The player references did not agree on a single writable field-world slot.");
        if (site == CompanionDamage && lockRead.Rva != ObservedWorldSlotRva)
            return Reject(log, "The companion roster was verified for the Xbox PC field-world slot at +0x3119FF0.");

        worldSlot = moduleBase + lockRead.Rva;
        log($"Xbox PC baseline verified. Field world +0x{lockRead.Rva:X}, enemy vtable +0x{EnemyVtableRva:X}, hook +0x{site.Rva:X}.");
        return true;
    }

    // Called after the two field readers have verified the world slot for the base mod.
    internal static bool VerifyForcedEncounter(long imageBase, int imageSize, long worldSlot, ReadImage read, Action<string> log)
    {
        if (imageSize != XboxImageSize || worldSlot != imageBase + XboxWorldSlot ||
            !TryReadSections(read, imageSize, out var sections) ||
            !sections.Any(section => section.WritableData && section.Contains(XboxWorldSlot, sizeof(long))))
            return Reject(log, "The Xbox PC encounter hook requires the observed field world.");

        var code = sections.Find(section => section.ReadableCode && section.Contains(ForcedEncounter.Rva, ForcedEncounter.Original.Length));
        if (code.Length == 0 || !ForcedEncounter.HasOriginal(read) ||
            !code.Contains(EncounterPrecheck.Rva, EncounterPrecheck.Original.Length) || !EncounterPrecheck.HasOriginal(read))
            return Reject(log, "The original encounter request and normal hit branch could not be verified.");

        Span<byte> window = stackalloc byte[EncounterCode.Max(check => check.Bytes.Length)];
        foreach (var (rva, bytes) in EncounterCode)
        {
            var actual = window[..bytes.Length];
            if (!code.Contains(rva, actual.Length) || !read(rva, actual) || !actual.SequenceEqual(bytes))
                return Reject(log, $"The original encounter instructions differ at +0x{rva:X}.");
        }

        var playerType = XboxUiLayout.ReadTypeInfo(imageBase, read, sections, XboxUiLayout.PlayerVtable,
            ".?AVfldPlayer@fld@app@@\0"u8);
        var encounterType = XboxUiLayout.ReadTypeInfo(imageBase, read, sections, EncounterActionVtableRva,
            ".?AVfldCharaAct_Encount@fld@app@@\0"u8);
        if (playerType == 0 || playerType != encounterType ||
            !MatchesPointer(XboxUiLayout.PlayerVtable + 0x1D0, 0x6815A0) ||
            !MatchesPointer(EncounterArrayVtableRva + 0x10, 0x649590))
            return Reject(log, "The player dispatch or action 0x41 does not match the Xbox PC capture.");

        log($"Encounter check: current field enemy roster verified, action 0x41 fldCharaAct_Encount, " +
            $"decision +0x{ForcedEncounter.Rva:X}, normal hit reaction +0x{PlayerDamageReactionRva:X}.");
        return true;

        bool MatchesPointer(int slot, int target)
        {
            Span<byte> pointer = stackalloc byte[sizeof(long)];
            return sections.Any(section => section.ReadableData && !section.WritableData && section.Contains(slot, sizeof(long))) &&
                read(slot, pointer) && BinaryPrimitives.ReadInt64LittleEndian(pointer) == imageBase + target;
        }
    }

    private static bool VerifyCompanionDispatch(long moduleBase, Section code, List<Section> sections, ReadImage read, Action<string> log)
    {
        var call = FieldDispatchReturnRva - FieldDispatchCode.Length;
        Span<byte> window = stackalloc byte[FieldDispatchCode.Length];
        var rejection = window[..FieldRejectionCode.Length];
        if (!code.Contains(call, window.Length) || !read(call, window) || !window.SequenceEqual(FieldDispatchCode) ||
            !code.Contains(FieldRejectionRva, rejection.Length) || !read(FieldRejectionRva, rejection) ||
            !rejection.SequenceEqual(FieldRejectionCode))
            return Reject(log, "The verified field dispatch or rejection path differs from the companion hit capture.");

        Span<byte> slot = stackalloc byte[sizeof(long)];
        const int handlerSlot = EnemyVtableRva + 0x1D0;
        if (!sections.Any(section => section.ReadableData && section.Contains(handlerSlot, sizeof(long))))
            return Reject(log, "The enemy field dispatch slot is outside readable data.");
        if (!read(handlerSlot, slot) || BinaryPrimitives.ReadInt64LittleEndian(slot) != moduleBase + FieldDamageRva)
            return Reject(log, "The enemy vtable does not dispatch to the verified field routine.");
        if (!HasMemberType(moduleBase, sections, read))
            return Reject(log, "The field member vtable does not identify app::fld::fldMember.");

        log($"Companion check: member vtable +0x{MemberVtableRva:X}, dispatch return +0x{FieldDispatchReturnRva:X}, early exit +0x{FieldRejectionRva:X}.");
        return true;
    }

    private static bool HasMemberType(long moduleBase, List<Section> sections, ReadImage read)
    {
        const int locatorSlot = MemberVtableRva - sizeof(long);
        const int locatorSize = 24;
        const int nameOffset = 16;
        if (!sections.Any(section => section.ReadableData && section.Contains(locatorSlot, 2 * sizeof(long))))
            return false;

        Span<byte> locator = stackalloc byte[locatorSize];
        if (!read(locatorSlot, locator[..sizeof(long)]))
            return false;
        var address = BinaryPrimitives.ReadInt64LittleEndian(locator);
        if (address < moduleBase || address > moduleBase + XboxImageSize - locatorSize)
            return false;
        var rva = (int)(address - moduleBase);
        if (!sections.Any(section => section.ReadableData && section.Contains(rva, locatorSize)) || !read(rva, locator) ||
            BinaryPrimitives.ReadUInt32LittleEndian(locator) != 1 || BinaryPrimitives.ReadUInt32LittleEndian(locator[20..]) != rva)
            return false;

        var expected = ".?AVfldMember@fld@app@@\0"u8;
        var typeRva = BinaryPrimitives.ReadUInt32LittleEndian(locator[12..]);
        if (typeRva == 0 || typeRva > XboxImageSize - nameOffset - expected.Length)
            return false;
        var nameRva = (int)typeRva + nameOffset;
        var nameLength = expected.Length;
        Span<byte> name = stackalloc byte[nameLength];
        return sections.Any(section => section.ReadableData && section.Contains(nameRva, nameLength)) &&
            read(nameRva, name) && name.SequenceEqual(expected);
    }

    private static void AddRipLoads(ReadOnlySpan<byte> code, int codeRva, int starts,
        ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> suffix, ref (int Count, long Rva) matches)
    {
        var length = prefix.Length + sizeof(int) + suffix.Length;
        var limit = Math.Min(starts, code.Length - length + 1);
        for (var start = 0; start < limit;)
        {
            var offset = code[start..].IndexOf(prefix);
            if (offset < 0 || offset >= limit - start)
                break;
            var position = start + offset;
            start = position + 1;
            var displacement = position + prefix.Length;
            var next = displacement + sizeof(int);
            if (!code.Slice(next, suffix.Length).SequenceEqual(suffix))
                continue;
            matches = (matches.Count + 1, (long)codeRva + next + BinaryPrimitives.ReadInt32LittleEndian(code[displacement..]));
        }
    }

    private static bool Reject(Action<string> log, string reason)
    {
        log($"Inactive: {reason}");
        return false;
    }
}
