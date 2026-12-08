using System.Buffers.Binary;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>
/// The "pb" texture (version 5). A 0x80-byte header, then the palette, then the pixels.
/// <list type="bullet">
/// <item>0x04 data size after the header; 0x08 width, 0x0A height (u16)</item>
/// <item>0x0C format: 4 is 8-bit indexed (256-colour palette), 6 is 4-bit indexed (16 colours),
/// 0 is a compressed 32-bit image that is not decoded yet</item>
/// <item>0x1C mip count; 0x24 the offsets of mips 1.. from the first pixel</item>
/// </list>
/// Pixels are linear, not GS-swizzled. 256-colour palettes use the PS2 CSM1 order, where
/// entries 8–15 and 16–23 of every 32 are swapped. Alpha is PS2 style (0x80 is opaque) when
/// no entry goes above 0x80.
/// </summary>
internal static class PbTexture
{
    public const int HeaderSize = 0x80;

    public static bool IsTexture(ReadOnlySpan<byte> data) =>
        data.Length >= HeaderSize && data[0] == (byte)'p' && data[1] == (byte)'b' && data[2] == 5 && data[3] == 0;

    public static (int Width, int Height, int Format, int DataSize) ReadHeader(ReadOnlySpan<byte> data)
    {
        if (!IsTexture(data))
        {
            throw new InvalidDataException("Not a pb texture.");
        }

        return (
            BinaryPrimitives.ReadUInt16LittleEndian(data[8..]),
            BinaryPrimitives.ReadUInt16LittleEndian(data[10..]),
            BinaryPrimitives.ReadInt32LittleEndian(data[12..]),
            BinaryPrimitives.ReadInt32LittleEndian(data[4..]));
    }

    /// <summary>Total bytes the texture occupies, header included.</summary>
    public static int TotalSize(ReadOnlySpan<byte> data) => HeaderSize + ReadHeader(data).DataSize;

    public static string FormatName(int format) => format switch
    {
        4 => "PSMT8 (8-bit indexed)",
        6 => "PSMT4 (4-bit indexed)",
        0 => "compressed RGBA32",
        _ => $"format {format}"
    };

    public static TextureAsset Read(ReadOnlySpan<byte> data, string name)
    {
        var (width, height, format, dataSize) = ReadHeader(data);
        var formatName = FormatName(format);
        if (width <= 0 || height <= 0 || width > 4096 || height > 4096)
        {
            throw new InvalidDataException($"Texture size {width}x{height} is out of range.");
        }

        if (format is not (4 or 6))
        {
            var why = format == 0
                ? "This texture is stored compressed (format 0), which is not decoded yet."
                : $"Texture format {format} is not decoded yet.";
            return new TextureAsset(name, width, height, 1, null, false, formatName, null, why);
        }

        var bits = format == 4 ? 8 : 4;
        var colours = 1 << bits;
        var paletteBytes = colours * 4;
        var pixelBytes = ((width * height * bits) + 7) / 8;
        if (HeaderSize + paletteBytes + pixelBytes > data.Length || paletteBytes + pixelBytes > dataSize)
        {
            throw new InvalidDataException("The texture is shorter than its size says.");
        }

        var palette = ReadPalette(data.Slice(HeaderSize, paletteBytes), colours);
        var pixels = data.Slice(HeaderSize + paletteBytes, pixelBytes);
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            int index = bits == 8 ? pixels[i] : (pixels[i >> 1] >> ((i & 1) * 4)) & 0x0F;
            BinaryPrimitives.WriteUInt32LittleEndian(rgba.AsSpan(i * 4), palette[index]);
        }

        var mips = data[0x1C];
        return new TextureAsset(name, width, height, 1, rgba, true, formatName, null, mips > 1 ? $"PS2, {mips} mip levels" : "PS2");
    }

    /// <summary>Palette as packed RGBA (little-endian R,G,B,A bytes), in pixel-index order.</summary>
    internal static uint[] ReadPalette(ReadOnlySpan<byte> bytes, int colours)
    {
        var maxAlpha = 0;
        for (var i = 0; i < colours; i++)
        {
            maxAlpha = Math.Max(maxAlpha, bytes[(i * 4) + 3]);
        }

        var palette = new uint[colours];
        for (var i = 0; i < colours; i++)
        {
            var stored = colours == 256 ? Csm1(i) : i;
            var p = bytes.Slice(stored * 4, 4);
            int alpha = p[3];
            alpha = maxAlpha == 0 ? 255 : maxAlpha <= 0x80 ? Math.Min(255, alpha * 2) : alpha;
            palette[i] = (uint)(p[0] | (p[1] << 8) | (p[2] << 16) | (alpha << 24));
        }

        return palette;
    }

    /// <summary>The CSM1 palette order swaps bits 3 and 4 of the index.</summary>
    internal static int Csm1(int index) => (index & 0xE7) | ((index & 0x10) >> 1) | ((index & 0x08) << 1);

    /// <summary>Builds a texture. Used by tests to make fixtures.</summary>
    public static byte[] Build(int width, int height, int format, ReadOnlySpan<byte> palette, ReadOnlySpan<byte> pixels)
    {
        var dataSize = (palette.Length + pixels.Length + 15) / 16 * 16;
        var output = new byte[HeaderSize + dataSize];
        output[0] = (byte)'p';
        output[1] = (byte)'b';
        output[2] = 5;
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), dataSize);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(8), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(10), (ushort)height);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(12), format);
        output[0x1C] = 1;
        palette.CopyTo(output.AsSpan(HeaderSize));
        pixels.CopyTo(output.AsSpan(HeaderSize + palette.Length));
        return output;
    }
}
