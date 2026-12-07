using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Diablo3;

public sealed record D3TextureHeader(int Format, int Width, int Height, int MipCount, int DataOffset, int DataSize);

/// <summary>
/// Console Textures SNO (.tex). Header fields sit 8 bytes later than on PC: format 0x10, width 0x14, height 0x18,
/// mip count 0x20 and the mip 0 pointer at 0x30 (data offsets). Pixel data is tiled per console: Xbox 360 tiles
/// with 16-bit words swapped, PS3 is linear, Switch is block-linear behind a 512-byte NvFD header.
/// </summary>
public static class D3Texture
{
    public const int SwitchHeaderSize = 512;

    public static D3TextureHeader ReadHeader(SnoFile sno)
    {
        var (offset, size) = sno.Pointer(0x30);
        return new D3TextureHeader(sno.I32(0x10), sno.I32(0x14), sno.I32(0x18), sno.I32(0x20), offset, size);
    }

    /// <summary>Pixel format name, bytes per element and whether an element is a 4x4 block.</summary>
    public static (string Name, int Bytes, bool Block)? Format(int format) => format switch
    {
        0 => ("ARGB8", 4, false),
        4 => ("ARGB1555", 2, false),
        7 => ("L8", 1, false),
        9 or 10 => ("DXT1", 8, true),
        11 => ("DXT3", 16, true),
        12 => ("DXT5", 16, true),
        _ => null
    };

    public static TextureAsset Read(byte[] data, ConsolePlatform platform, string name)
    {
        var sno = new SnoFile(data);
        var header = ReadHeader(sno);
        if (header.Width is <= 0 or > 16384 || header.Height is <= 0 or > 16384)
        {
            throw new InvalidDataException($"Texture size {header.Width} x {header.Height} is not plausible.");
        }

        var layout = Format(header.Format);
        var label = $"{layout?.Name ?? $"format {header.Format}"} ({PlatformName(platform)})";
        if (layout is null)
        {
            return new TextureAsset(name, header.Width, header.Height, 1, null, false, label, null, $"Pixel format {header.Format} is not decoded yet.");
        }

        if (platform == ConsolePlatform.Unknown)
        {
            return new TextureAsset(name, header.Width, header.Height, 1, null, false, label, null, "The console this texture came from is not known, so its tiling is not either.");
        }

        var (format, bytes, block) = layout.Value;
        var pixels = sno.Span(header.DataOffset, header.DataSize);
        if (platform == ConsolePlatform.Switch && pixels.Length > SwitchHeaderSize && pixels[..4].SequenceEqual("NvFD"u8))
        {
            pixels = pixels[SwitchHeaderSize..];
        }

        var wide = block ? Math.Max(1, (header.Width + 3) / 4) : header.Width;
        var high = block ? Math.Max(1, (header.Height + 3) / 4) : header.Height;
        var linear = Untile(pixels, wide, high, bytes, platform, out var complete);
        if (platform == ConsolePlatform.Xbox360 && block)
        {
            SwapWords(linear, 2);
        }

        var rgba = block
            ? BlockCompression.Decode(linear, header.Width, header.Height, format)
            : Uncompressed(linear, header.Width, header.Height, header.Format, sno.BigEndian);
        var note = complete ? null : "The pixel data ends early; the rest of the image is left blank.";
        return new TextureAsset(name, header.Width, header.Height, 1, rgba, true, label, null, note);
    }

    private static byte[] Untile(ReadOnlySpan<byte> source, int wide, int high, int bytes, ConsolePlatform platform, out bool complete)
    {
        var output = new byte[wide * high * bytes];
        var blockHeight = TextureSwizzle.TegraBlockHeight(high);
        complete = true;
        for (var y = 0; y < high; y++)
        {
            for (var x = 0; x < wide; x++)
            {
                var from = platform switch
                {
                    ConsolePlatform.Xbox360 => TextureSwizzle.Xbox360(x, y, wide, bytes) * bytes,
                    ConsolePlatform.Switch => TextureSwizzle.Tegra(x, y, wide, bytes, blockHeight),
                    _ => ((y * wide) + x) * bytes
                };
                if (from < 0 || from + bytes > source.Length)
                {
                    complete = false;
                    continue;
                }

                source.Slice(from, bytes).CopyTo(output.AsSpan(((y * wide) + x) * bytes));
            }
        }

        return output;
    }

    /// <summary>Reverses each group of <paramref name="size"/> bytes (2 for the 360's 16-bit word swap).</summary>
    private static void SwapWords(byte[] data, int size)
    {
        for (var i = 0; i + size <= data.Length; i += size)
        {
            Array.Reverse(data, i, size);
        }
    }

    private static byte[] Uncompressed(byte[] linear, int width, int height, int format, bool bigEndian)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var o = i * 4;
            switch (format)
            {
                case 0:
                {
                    // ARGB in a 32-bit value: A R G B in memory when big-endian, B G R A when little-endian.
                    var p = i * 4;
                    var (a, r, g, b) = bigEndian
                        ? (linear[p], linear[p + 1], linear[p + 2], linear[p + 3])
                        : (linear[p + 3], linear[p + 2], linear[p + 1], linear[p]);
                    (rgba[o], rgba[o + 1], rgba[o + 2], rgba[o + 3]) = (r, g, b, a);
                    break;
                }

                case 4:
                {
                    var p = i * 2;
                    var value = bigEndian ? (linear[p] << 8) | linear[p + 1] : (linear[p + 1] << 8) | linear[p];
                    rgba[o] = (byte)(((value >> 10) & 31) * 255 / 31);
                    rgba[o + 1] = (byte)(((value >> 5) & 31) * 255 / 31);
                    rgba[o + 2] = (byte)((value & 31) * 255 / 31);
                    rgba[o + 3] = (byte)((value >> 15) * 255);
                    break;
                }

                default:
                    rgba[o] = rgba[o + 1] = rgba[o + 2] = linear[i];
                    rgba[o + 3] = 255;
                    break;
            }
        }

        return rgba;
    }

    public static string PlatformName(ConsolePlatform platform) => platform switch
    {
        ConsolePlatform.Xbox360 => "Xbox 360 tiled",
        ConsolePlatform.PS3 => "PS3 linear",
        ConsolePlatform.Switch => "Switch block-linear",
        _ => "unknown console"
    };
}
