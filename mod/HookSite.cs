using System.Buffers.Binary;
using Reloaded.Hooks.Definitions.Enums;

namespace Metaphor.FieldCombat;

internal sealed class HookSite(int rva, int length, string bytes, string program, string effect,
    AsmHookBehaviour behaviour = AsmHookBehaviour.ExecuteFirst)
{
    private readonly byte[] original = Convert.FromHexString(bytes);

    internal int Rva { get; } = rva;
    internal int Length { get; } = length;
    internal ReadOnlySpan<byte> Original => original;
    internal string Program { get; } = program;
    internal string Effect { get; } = effect;
    internal AsmHookBehaviour Behaviour { get; } = behaviour;

    internal bool HasOriginal(ReadImage read)
    {
        Span<byte> actual = stackalloc byte[original.Length];
        return read(Rva, actual) && actual.SequenceEqual(original);
    }

    internal bool MatchesRelativeJump(ReadOnlySpan<byte> window)
    {
        // Reloaded uses a five-byte near jump and fills the remainder of the displaced instructions with NOPs.
        if (window.Length != original.Length || window[0] != 0xE9 ||
            window[5..Length].IndexOfAnyExcept((byte)0x90) >= 0 || !window[Length..].SequenceEqual(original.AsSpan(Length)))
            return false;
        var target = 5L + BinaryPrimitives.ReadInt32LittleEndian(window[1..]);
        return target < 0 || target >= window.Length;
    }
}
