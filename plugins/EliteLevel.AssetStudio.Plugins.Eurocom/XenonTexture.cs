using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

/// <summary>
/// Xbox 360 texture resources: width and height (u16) at 0x24 and 0x26, mip count at 0x2D and the
/// engine format at 0x2F (1 DXT5, 4 DXT1, 6 L8, 0x0C DXN); a relative pointer at 0x7C gives the pixels
/// (0x1000 in every file seen). Animated textures hold several frames. Pixels are 360-tiled with
/// 16-bit words byte-swapped. The first mip of the first frame is decoded.
/// </summary>
public static class XenonTexture
{
    public const byte Dxt5 = 0x01;
    public const byte Dxt1 = 0x04;
    public const byte L8 = 0x06;
    public const byte Dxn = 0x0C;
    private const int PixelStart = 0x1000;

    public static string NameOf(byte format) => format switch
    {
        Dxt1 => "DXT1",
        Dxt5 => "DXT5",
        Dxn => "DXN",
        L8 => "L8",
        _ => $"x360-format-0x{format:X2}"
    };

    public static TextureAsset Read(ReadOnlySpan<byte> resource, string name)
    {
        if (resource.Length < 0x80 || resource[3] != 0x08)
        {
            throw new InvalidDataException("This resource is not a texture.");
        }

        var width = XenonEdb.U16(resource, 0x24);
        var height = XenonEdb.U16(resource, 0x26);
        var frames = Math.Max(1, (int)resource[0x2A]);
        var format = resource[0x2F];

        // Single images point at their pixels from 0x7C; animated ones (frame count at 0x2A) keep a frame
        // table instead. Every texture seen starts its first frame at 0x1000.
        var pixels = 0x7C + (int)XenonEdb.U32(resource, 0x7C);
        if (pixels < 0x80 || pixels >= resource.Length)
        {
            pixels = PixelStart;
        }

        if (width == 0 || height == 0 || pixels >= resource.Length)
        {
            throw new InvalidDataException($"Texture header is not plausible ({width}x{height}, pixels at 0x{pixels:X}).");
        }

        var formatName = NameOf(format);
        var note = frames > 1 ? $"Xbox 360 tiled, frame 1 of {frames}" : "Xbox 360 tiled";
        if (format is not (Dxt1 or Dxt5 or Dxn or L8))
        {
            return new TextureAsset(name, width, height, frames, null, false, formatName, null, $"Xbox 360 format 0x{format:X2} is not decoded yet.");
        }

        byte[] rgba;
        bool complete;
        if (format == L8)
        {
            var luminance = Untile(resource[pixels..], width, height, 1, out complete);
            rgba = new byte[width * height * 4];
            for (var i = 0; i < luminance.Length; i++)
            {
                rgba[(i * 4)] = rgba[(i * 4) + 1] = rgba[(i * 4) + 2] = luminance[i];
                rgba[(i * 4) + 3] = 255;
            }
        }
        else
        {
            var blockBytes = format == Dxt1 ? 8 : 16;
            var linear = Untile(resource[pixels..], Math.Max(1, (width + 3) / 4), Math.Max(1, (height + 3) / 4), blockBytes, out complete);
            if (format == Dxn)
            {
                rgba = DecodeDxn(linear, width, height);
            }
            else if (!PcPixels.TryDecode(linear, width, height, format == Dxt1 ? PcPixels.Dxt1 : PcPixels.Dxt5, out rgba))
            {
                throw new InvalidDataException($"{formatName} pixels did not decode.");
            }
        }

        return new TextureAsset(name, width, height, 1, rgba, true, formatName, null,
            complete ? note : note + "; pixel data is shorter than the image");
    }

    /// <summary>Reorders 360-tiled blocks into rows; blocks of two or more bytes have each 16-bit word swapped to little-endian.</summary>
    internal static byte[] Untile(ReadOnlySpan<byte> source, int wide, int high, int bytes, out bool complete)
    {
        var output = new byte[wide * high * bytes];
        complete = true;
        for (var y = 0; y < high; y++)
        {
            for (var x = 0; x < wide; x++)
            {
                var from = TextureSwizzle.Xbox360(x, y, wide, bytes) * bytes;
                if (from < 0 || from + bytes > source.Length)
                {
                    complete = false;
                    continue;
                }

                var to = ((y * wide) + x) * bytes;
                if (bytes == 1)
                {
                    output[to] = source[from];
                    continue;
                }

                for (var i = 0; i < bytes; i += 2)
                {
                    output[to + i] = source[from + i + 1];
                    output[to + i + 1] = source[from + i];
                }
            }
        }

        return output;
    }

    /// <summary>DXN (BC5): two BC4 channels for X and Y; Z is rebuilt so normal maps look like normal maps.</summary>
    internal static byte[] DecodeDxn(ReadOnlySpan<byte> blocks, int width, int height)
    {
        var output = new byte[width * height * 4];
        var wide = Math.Max(1, (width + 3) / 4);
        var high = Math.Max(1, (height + 3) / 4);
        Span<byte> red = stackalloc byte[16];
        Span<byte> green = stackalloc byte[16];
        for (var by = 0; by < high; by++)
        {
            for (var bx = 0; bx < wide; bx++)
            {
                var block = ((by * wide) + bx) * 16;
                if (block + 16 > blocks.Length)
                {
                    continue;
                }

                Channel(blocks.Slice(block, 8), red);
                Channel(blocks.Slice(block + 8, 8), green);
                for (var i = 0; i < 16; i++)
                {
                    var x = (bx * 4) + (i & 3);
                    var y = (by * 4) + (i >> 2);
                    if (x >= width || y >= height)
                    {
                        continue;
                    }

                    var nx = (red[i] / 127.5f) - 1f;
                    var ny = (green[i] / 127.5f) - 1f;
                    var nz = MathF.Sqrt(MathF.Max(0f, 1f - (nx * nx) - (ny * ny)));
                    var at = ((y * width) + x) * 4;
                    output[at] = red[i];
                    output[at + 1] = green[i];
                    output[at + 2] = (byte)Math.Clamp((int)MathF.Round((nz + 1f) * 127.5f), 0, 255);
                    output[at + 3] = 255;
                }
            }
        }

        return output;
    }

    private static void Channel(ReadOnlySpan<byte> block, Span<byte> values)
    {
        Span<int> palette = stackalloc int[8];
        int a = block[0], b = block[1];
        palette[0] = a;
        palette[1] = b;
        if (a > b)
        {
            for (var i = 1; i < 7; i++)
            {
                palette[i + 1] = (((7 - i) * a) + (i * b)) / 7;
            }
        }
        else
        {
            for (var i = 1; i < 5; i++)
            {
                palette[i + 1] = (((5 - i) * a) + (i * b)) / 5;
            }

            palette[6] = 0;
            palette[7] = 255;
        }

        ulong bits = 0;
        for (var i = 0; i < 6; i++)
        {
            bits |= (ulong)block[2 + i] << (8 * i);
        }

        for (var i = 0; i < 16; i++)
        {
            values[i] = (byte)palette[(int)((bits >> (3 * i)) & 7)];
        }
    }
}
