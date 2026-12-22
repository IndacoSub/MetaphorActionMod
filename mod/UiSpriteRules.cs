using System.Buffers.Binary;

namespace Metaphor.FieldCombat;

internal static class UiSpriteRules
{
    // SSAppRenderArg holds four XYZ/RGBA/UV vertices, five floats and a Boolean.
    internal const int ArgumentSize = 0x78;
    internal const int MaxName = 96;

    internal readonly record struct Part(bool Camp, bool Mask);

    internal static Part Classify(ReadOnlySpan<byte> name, bool campOwner = false)
    {
        Span<byte> normalized = stackalloc byte[MaxName * 2 + 2];
        var length = 1;
        normalized[0] = (byte)'_';
        foreach (var character in name)
        {
            if (length >= normalized.Length - 2)
                return default;
            if (character is >= (byte)'A' and <= (byte)'Z')
            {
                if (normalized[length - 1] is >= (byte)'a' and <= (byte)'z')
                    normalized[length++] = (byte)'_';
                normalized[length++] = (byte)(character + 32);
            }
            else if (character is >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9')
            {
                if (character <= (byte)'9' && normalized[length - 1] is >= (byte)'a' and <= (byte)'z')
                    normalized[length++] = (byte)'_';
                normalized[length++] = character;
            }
            else if (normalized[length - 1] != (byte)'_')
                normalized[length++] = (byte)'_';
        }
        normalized[length++] = (byte)'_';
        var tokens = normalized[..length];
        var mask = tokens.IndexOf("_mask_"u8) >= 0 || tokens.IndexOf("_stencil_"u8) >= 0;
        var camp = campOwner || tokens.IndexOf("_camp_"u8) >= 0;
        return new(camp, mask);
    }

    internal static bool IsSymbol(ReadOnlySpan<byte> name)
    {
        if (name.IsEmpty || name.Length >= MaxName)
            return false;
        foreach (var character in name)
            if (character is not (>= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or
                >= (byte)'0' and <= (byte)'9' or (byte)'_' or (byte)'-' or (byte)'/' or (byte)'.' or (byte)':'))
                return false;
        return true;
    }

    internal static Part ClassifyNativePart(ReadOnlySpan<byte> atlas, ReadOnlySpan<byte> animation, ReadOnlySpan<byte> name)
    {
        var atlasPart = Classify(atlas);
        var animationPart = Classify(animation);
        var part = Classify(name);
        var campCursor = atlas.SequenceEqual("cursor_anime"u8) && animation.SequenceEqual("paint_anime"u8);
        return new(atlasPart.Camp || animationPart.Camp || part.Camp || campCursor,
            atlasPart.Mask || animationPart.Mask || part.Mask);
    }

    internal static int NativeOpacity(Part part, int partType, int original, int percentage)
    {
        // Change only normal drawable parts. Their parent animation and mask retain the stock alpha.
        if (partType != 1 || part.Mask || original is < 0 or > 255 || percentage is < 0 or > 100)
            return original;
        return ScaleOpacity(original, percentage);
    }

    internal static bool TryScaleAlpha(Span<byte> argument, int percent)
    {
        const int stride = 24;
        if (argument.Length != ArgumentSize || argument[0x74] > 1 || percent is < 0 or > 100)
            return false;

        for (var vertex = 0; vertex < 4; vertex++)
        {
            var start = vertex * stride;
            for (var offset = 0; offset < 12; offset += 4)
                if (!ValidFloat(argument[(start + offset)..], 1_000_000))
                    return false;
            if (!ValidFloat(argument[(start + 16)..], 64) || !ValidFloat(argument[(start + 20)..], 64))
                return false;
        }
        for (var offset = 0x60; offset < 0x74; offset += 4)
            if (!ValidFloat(argument[offset..], 1_000_000))
                return false;

        for (var vertex = 0; vertex < 4; vertex++)
        {
            ref var alpha = ref argument[vertex * stride + 15];
            alpha = (byte)ScaleOpacity(alpha, percent);
        }
        return true;
    }

    private static int ScaleOpacity(int original, int percent) => (original * percent + 50) / 100;

    private static bool ValidFloat(ReadOnlySpan<byte> bytes, float limit) =>
        Math.Abs(BinaryPrimitives.ReadSingleLittleEndian(bytes)) <= limit;
}
