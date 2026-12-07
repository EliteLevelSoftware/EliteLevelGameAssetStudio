using System.Buffers.Binary;

namespace EliteLevel.AssetStudio.Plugins.Diablo3;

/// <summary>DXT1, DXT3 and DXT5 decoding from blocks in row order (little-endian, as on PC) to RGBA.</summary>
public static class BlockCompression
{
    public static int BytesPerBlock(string fourCc) => fourCc == "DXT1" ? 8 : 16;

    public static byte[] Decode(ReadOnlySpan<byte> blocks, int width, int height, string fourCc)
    {
        var rgba = new byte[width * height * 4];
        var bytes = BytesPerBlock(fourCc);
        var blocksWide = Math.Max(1, (width + 3) / 4);
        var blocksHigh = Math.Max(1, (height + 3) / 4);
        Span<byte> colors = stackalloc byte[16];
        Span<byte> alpha = stackalloc byte[16];
        for (var by = 0; by < blocksHigh; by++)
        {
            for (var bx = 0; bx < blocksWide; bx++)
            {
                var at = ((by * blocksWide) + bx) * bytes;
                if (at + bytes > blocks.Length)
                {
                    return rgba;
                }

                var block = blocks.Slice(at, bytes);
                alpha.Fill(255);
                var color = block;
                if (fourCc == "DXT3")
                {
                    for (var i = 0; i < 16; i++)
                    {
                        var packed = block[i / 2];
                        alpha[i] = (byte)(((i & 1) == 0 ? packed & 0x0F : packed >> 4) * 17);
                    }

                    color = block[8..];
                }
                else if (fourCc == "DXT5")
                {
                    InterpolatedAlpha(block, alpha);
                    color = block[8..];
                }

                ColorBlock(color, colors, fourCc == "DXT1");
                var bits = BinaryPrimitives.ReadUInt32LittleEndian(color[4..]);
                for (var i = 0; i < 16; i++)
                {
                    var x = (bx * 4) + (i & 3);
                    var y = (by * 4) + (i >> 2);
                    if (x >= width || y >= height)
                    {
                        continue;
                    }

                    var index = (int)((bits >> (2 * i)) & 3) * 4;
                    var pixel = ((y * width) + x) * 4;
                    rgba[pixel] = colors[index];
                    rgba[pixel + 1] = colors[index + 1];
                    rgba[pixel + 2] = colors[index + 2];
                    rgba[pixel + 3] = (byte)(colors[index + 3] * alpha[i] / 255);
                }
            }
        }

        return rgba;
    }

    private static void ColorBlock(ReadOnlySpan<byte> block, Span<byte> colors, bool punchThrough)
    {
        var c0 = BinaryPrimitives.ReadUInt16LittleEndian(block);
        var c1 = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
        Expand(c0, colors);
        Expand(c1, colors[4..]);
        var fourColors = c0 > c1 || !punchThrough;
        for (var channel = 0; channel < 3; channel++)
        {
            int a = colors[channel];
            int b = colors[4 + channel];
            colors[8 + channel] = (byte)(fourColors ? ((2 * a) + b) / 3 : (a + b) / 2);
            colors[12 + channel] = (byte)(fourColors ? (a + (2 * b)) / 3 : 0);
        }

        colors[8 + 3] = 255;
        colors[12 + 3] = (byte)(fourColors ? 255 : 0);
    }

    private static void Expand(ushort value, Span<byte> rgba)
    {
        var r = (value >> 11) & 0x1F;
        var g = (value >> 5) & 0x3F;
        var b = value & 0x1F;
        rgba[0] = (byte)((r << 3) | (r >> 2));
        rgba[1] = (byte)((g << 2) | (g >> 4));
        rgba[2] = (byte)((b << 3) | (b >> 2));
        rgba[3] = 255;
    }

    private static void InterpolatedAlpha(ReadOnlySpan<byte> block, Span<byte> alpha)
    {
        Span<byte> palette = stackalloc byte[8];
        palette[0] = block[0];
        palette[1] = block[1];
        if (block[0] > block[1])
        {
            for (var i = 1; i <= 6; i++)
            {
                palette[i + 1] = (byte)((((7 - i) * block[0]) + (i * block[1])) / 7);
            }
        }
        else
        {
            for (var i = 1; i <= 4; i++)
            {
                palette[i + 1] = (byte)((((5 - i) * block[0]) + (i * block[1])) / 5);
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
            alpha[i] = palette[(int)((bits >> (3 * i)) & 7)];
        }
    }
}
