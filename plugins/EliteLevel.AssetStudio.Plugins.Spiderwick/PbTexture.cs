using System.Buffers.Binary;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>
/// The "pb" texture (version 5). A 0x80-byte header, then the palette, then the pixels.
/// <list type="bullet">
/// <item>0x04 data size after the header; 0x08 width, 0x0A height (u16)</item>
/// <item>0x0C format: 4 is 8-bit indexed (256-colour palette), 6 is 4-bit indexed (16 colours),
/// 0 is a 32-bit image, almost always compressed as a PS2 IPU stream (see <see cref="IpuTexture"/>);
/// when the data is a full width × height × 4 with no IPU end code it is plain RGBA</item>
/// <item>0x1C mip count; 0x24 the offsets of mips 1.. from the first pixel</item>
/// <item>0x58 layout: 4 means the pixels are stored linear; 0 means they are stored in GS
/// memory order (written as 32-bit pixels, read back as 8- or 4-bit), except for a texture as
/// wide as a GS page but shorter than one (128×32 8-bit, 128×64 4-bit), which is linear</item>
/// </list>
/// 256-colour palettes use the PS2 CSM1 order, where entries 8–15 and 16–23 of every 32 are
/// swapped. Alpha is PS2 style (0x80 is opaque) when no entry goes above 0x80; 16-colour
/// palettes on the disc use the full 0–255 range.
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
        0 => "IPU compressed RGBA32",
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

        if (format == 0)
        {
            var stream = data.Slice(HeaderSize, Math.Min(dataSize, data.Length - HeaderSize));
            if (!IpuTexture.HasEndCode(stream) && stream.Length >= width * height * 4)
            {
                return new TextureAsset(name, width, height, 1, ReadRgba32(stream, width * height), true, "RGBA32", null, "PS2");
            }

            var decoded = IpuTexture.Decode(stream, width, height);
            return new TextureAsset(name, width, height, 1, decoded, true, formatName, null, "PS2, IPU compressed");
        }

        if (format is not (4 or 6))
        {
            return new TextureAsset(name, width, height, 1, null, false, formatName, null, $"Texture format {format} is not decoded yet.");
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
        var swizzled = IsSwizzled(data, width, height, bits);
        var indices = bits == 8
            ? swizzled ? Unswizzle8(pixels, width, height) : pixels.ToArray()
            : swizzled ? Unswizzle4(pixels, width, height) : Unpack4(pixels, width, height);
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(rgba.AsSpan(i * 4), palette[indices[i]]);
        }

        var mips = data[0x1C];
        var note = mips > 1 ? $"PS2, {mips} mip levels" : "PS2";
        return new TextureAsset(name, width, height, 1, rgba, true, formatName, null, swizzled ? note + ", GS swizzled" : note);
    }

    /// <summary>True when the pixels are stored in GS memory order (see the type notes).</summary>
    internal static bool IsSwizzled(ReadOnlySpan<byte> data, int width, int height, int bits)
    {
        if (data.Length < 0x5C || BinaryPrimitives.ReadInt32LittleEndian(data[0x58..]) != 0)
        {
            return false;
        }

        var (pageWidth, pageHeight) = bits == 8 ? (128, 64) : (128, 128);
        var valid = width >= 16 && height >= 4 && (width & (width - 1)) == 0 && (height & (height - 1)) == 0;
        return valid && !(width >= pageWidth && height < pageHeight);
    }

    private static byte[] Unpack4(ReadOnlySpan<byte> pixels, int width, int height)
    {
        var output = new byte[width * height];
        for (var i = 0; i < output.Length; i++)
        {
            output[i] = (byte)((pixels[i >> 1] >> ((i & 1) * 4)) & 0x0F);
        }

        return output;
    }

    /// <summary>8-bit pixels that were uploaded as 32-bit (PSMCT32) and are read as PSMT8.</summary>
    internal static byte[] Unswizzle8(ReadOnlySpan<byte> source, int width, int height)
    {
        var output = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var block = ((y & ~0xF) * width) + ((x & ~0xF) * 2);
                var swap = (((y + 2) >> 2) & 1) * 4;
                var row = ((((y & ~3) >> 1) + (y & 1)) & 7);
                var column = (row * width * 2) + (((x + swap) & 7) * 4);
                var lane = ((y >> 1) & 1) + ((x >> 2) & 2);
                var at = block + column + lane;
                output[(y * width) + x] = at < source.Length ? source[at] : (byte)0;
            }
        }

        return output;
    }

    /// <summary>4-bit pixels that were uploaded as 32-bit (PSMCT32) and are read as PSMT4.</summary>
    internal static byte[] Unswizzle4(ReadOnlySpan<byte> source, int width, int height)
    {
        var output = new byte[width * height];
        var pagesWide = (width + 127) / 128;
        var pagesHigh = (height + 127) / 128;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var page = ((y & ~0x7F) / 128 * pagesWide) + ((x & ~0x7F) / 128);
                var pageY = page / pagesHigh * 32;
                var pageX = page % pagesHigh * 64;
                var pageAt = (pageY * height * 2) + (pageX * 4);
                var localX = x & 0x7F;
                var localY = y & 0x7F;
                var block = (((localX & ~0x1F) >> 1) * height) + ((localY & ~0xF) * 2);
                var swap = (((y + 2) >> 2) & 1) * 4;
                var row = (((y & ~3) >> 1) + (y & 1)) & 7;
                var column = (row * height * 2) + (((x + swap) & 7) * 4);
                var lane = (x >> 3) & 3;
                var nibble = (y >> 1) & 1;
                var at = pageAt + block + column + lane;
                output[(y * width) + x] = at < source.Length ? (byte)((source[at] >> (nibble * 4)) & 0x0F) : (byte)0;
            }
        }

        return output;
    }

    /// <summary>Plain 32-bit pixels (a few format 0 textures are stored uncompressed).</summary>
    private static byte[] ReadRgba32(ReadOnlySpan<byte> pixels, int count)
    {
        var output = pixels[..(count * 4)].ToArray();
        var maxAlpha = 0;
        for (var i = 0; i < count; i++)
        {
            maxAlpha = Math.Max(maxAlpha, output[(i * 4) + 3]);
        }

        if (maxAlpha <= 0x80)
        {
            for (var i = 0; i < count; i++)
            {
                output[(i * 4) + 3] = (byte)Math.Min(255, output[(i * 4) + 3] * 2);
            }
        }

        return output;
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
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0x58), 4);
        palette.CopyTo(output.AsSpan(HeaderSize));
        pixels.CopyTo(output.AsSpan(HeaderSize + palette.Length));
        return output;
    }
}
