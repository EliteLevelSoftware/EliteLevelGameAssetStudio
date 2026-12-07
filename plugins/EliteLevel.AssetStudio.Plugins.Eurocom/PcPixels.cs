namespace EliteLevel.AssetStudio.Plugins.Eurocom;

/// <summary>
/// PC texture formats. Indices and the uncompressed channel order follow the Eurochef PC decoder.
/// ARGB4 is named there and is not decoded.
/// </summary>
public static class PcPixels
{
    public const byte Rgb565 = 0;
    public const byte Argb1555 = 1;
    public const byte Dxt1 = 2;
    public const byte Dxt1Alpha = 3;
    public const byte Dxt2 = 4;
    public const byte Argb4 = 5;
    public const byte Argb8 = 6;
    public const byte Dxt3 = 7;
    public const byte Dxt4 = 8;
    public const byte Dxt5 = 9;

    public static string NameOf(byte format) => format switch
    {
        Rgb565 => "RGB565",
        Argb1555 => "ARGB1555",
        Dxt1 => "DXT1",
        Dxt1Alpha => "DXT1A",
        Dxt2 => "DXT2",
        Argb4 => "ARGB4",
        Argb8 => "ARGB8",
        Dxt3 => "DXT3",
        Dxt4 => "DXT4",
        Dxt5 => "DXT5",
        _ => $"format-0x{format:X2}"
    };

    public static int DataSize(int width, int height, int depth, byte format)
    {
        var pixels = width * height * depth;
        var bitsPerPixel = format switch
        {
            Rgb565 or Argb1555 or Argb4 => 16,
            Argb8 => 32,
            Dxt1 or Dxt1Alpha => 4,
            Dxt2 or Dxt3 or Dxt4 or Dxt5 => 8,
            _ => throw new InvalidDataException($"Texture format 0x{format:X2} is not a known PC format.")
        };
        return (pixels * bitsPerPixel + 7) / 8;
    }

    public static bool TryDecode(ReadOnlySpan<byte> input, int width, int height, byte format, out byte[] rgba)
    {
        rgba = [];
        if (width <= 0 || height <= 0 || format == Argb4)
        {
            return false;
        }

        var output = new byte[width * height * 4];
        switch (format)
        {
            case Argb8:
                DecodeArgb8(input, output);
                break;
            case Rgb565:
                DecodeRgb565(input, output);
                break;
            case Argb1555:
                DecodeArgb1555(input, output);
                break;
            case Dxt1:
            case Dxt1Alpha:
                DecodeBc1(input, width, height, output, format == Dxt1Alpha);
                break;
            case Dxt2:
            case Dxt3:
                DecodeBc2(input, width, height, output);
                break;
            case Dxt4:
            case Dxt5:
                DecodeBc3(input, width, height, output);
                break;
            default:
                return false;
        }

        rgba = output;
        return true;
    }

    private static void DecodeArgb8(ReadOnlySpan<byte> input, byte[] output)
    {
        for (var i = 0; i < output.Length; i += 4)
        {
            output[i] = input[i + 2];
            output[i + 1] = input[i + 1];
            output[i + 2] = input[i];
            output[i + 3] = input[i + 3];
        }
    }

    private static void DecodeRgb565(ReadOnlySpan<byte> input, byte[] output)
    {
        for (var i = 0; i < output.Length / 4; i++)
        {
            var value = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(input[(i * 2)..]);
            var pixel = i * 4;
            output[pixel] = (byte)(((value >> 11) & 0x1F) * 8);
            output[pixel + 1] = (byte)(((value >> 5) & 0x3F) * 4);
            output[pixel + 2] = (byte)((value & 0x1F) * 8);
            output[pixel + 3] = 255;
        }
    }

    private static void DecodeArgb1555(ReadOnlySpan<byte> input, byte[] output)
    {
        for (var i = 0; i < output.Length / 4; i++)
        {
            var b0 = input[i * 2];
            var b1 = input[i * 2 + 1];
            var blue = b0 & 0x1F;
            var green = (b0 >> 5) | ((b1 & 0x03) << 3);
            var red = (b1 & 0x7C) >> 2;
            var alpha = b1 >> 7;
            var pixel = i * 4;
            output[pixel] = (byte)(red * 8);
            output[pixel + 1] = (byte)(green * 8);
            output[pixel + 2] = (byte)(blue * 8);
            output[pixel + 3] = (byte)(alpha * 255);
        }
    }

    private static void DecodeBc1(ReadOnlySpan<byte> source, int width, int height, byte[] output, bool punchThrough)
    {
        var input = source.ToArray();
        var offset = 0;
        ForBlocks(width, height, (x0, y0) =>
        {
            var c0 = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(offset));
            var c1 = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(offset + 2));
            var bits = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(offset + 4));
            offset += 8;
            Span<byte> colors = stackalloc byte[16];
            Write565(c0, colors, 255);
            Write565(c1, colors[4..], 255);
            if (c0 > c1)
            {
                Mix(colors, 0, 4, 8, 2, 1, 255);
                Mix(colors, 4, 0, 12, 2, 1, 255);
            }
            else
            {
                Mix(colors, 0, 4, 8, 1, 1, 255);
                colors[12] = colors[13] = colors[14] = colors[15] = 0;
                _ = punchThrough;
            }

            BlitIndices(colors, bits, 2, x0, y0, width, height, output);
        });
    }

    private static void DecodeBc2(ReadOnlySpan<byte> source, int width, int height, byte[] output)
    {
        var input = source.ToArray();
        var offset = 0;
        ForBlocks(width, height, (x0, y0) =>
        {
            Span<byte> alpha = stackalloc byte[16];
            for (var i = 0; i < 16; i++)
            {
                var packed = input[offset + (i / 2)];
                var nibble = (i & 1) == 0 ? packed & 0x0F : packed >> 4;
                alpha[i] = (byte)(nibble * 17);
            }

            offset += 8;
            var c0 = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(offset));
            var c1 = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(offset + 2));
            var bits = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(offset + 4));
            offset += 8;
            Span<byte> colors = stackalloc byte[16];
            OpaqueBlock(c0, c1, colors);
            BlitIndices(colors, bits, 2, x0, y0, width, height, output, alpha);
        });
    }

    private static void DecodeBc3(ReadOnlySpan<byte> source, int width, int height, byte[] output)
    {
        var input = source.ToArray();
        var offset = 0;
        ForBlocks(width, height, (x0, y0) =>
        {
            var a0 = input[offset];
            var a1 = input[offset + 1];
            ulong abits = 0;
            for (var b = 0; b < 6; b++)
            {
                abits |= (ulong)input[offset + 2 + b] << (8 * b);
            }

            offset += 8;
            Span<byte> alpha = stackalloc byte[16];
            Span<byte> palette = stackalloc byte[8];
            palette[0] = a0;
            palette[1] = a1;
            if (a0 > a1)
            {
                for (var i = 1; i <= 6; i++)
                {
                    palette[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7);
                }
            }
            else
            {
                for (var i = 1; i <= 4; i++)
                {
                    palette[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5);
                }

                palette[6] = 0;
                palette[7] = 255;
            }

            for (var i = 0; i < 16; i++)
            {
                alpha[i] = palette[(int)(abits & 7)];
                abits >>= 3;
            }

            var c0 = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(offset));
            var c1 = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(input.AsSpan(offset + 2));
            var bits = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(offset + 4));
            offset += 8;
            Span<byte> colors = stackalloc byte[16];
            OpaqueBlock(c0, c1, colors);
            BlitIndices(colors, bits, 2, x0, y0, width, height, output, alpha);
        });
    }

    private static void OpaqueBlock(ushort c0, ushort c1, Span<byte> colors)
    {
        Write565(c0, colors, 255);
        Write565(c1, colors[4..], 255);
        Mix(colors, 0, 4, 8, 2, 1, 255);
        Mix(colors, 4, 0, 12, 2, 1, 255);
    }

    private static void ForBlocks(int width, int height, Action<int, int> block)
    {
        for (var y = 0; y < height; y += 4)
        {
            for (var x = 0; x < width; x += 4)
            {
                block(x, y);
            }
        }
    }

    private static void Write565(ushort value, Span<byte> destination, byte alpha)
    {
        destination[0] = (byte)(((value >> 11) & 0x1F) * 8);
        destination[1] = (byte)(((value >> 5) & 0x3F) * 4);
        destination[2] = (byte)((value & 0x1F) * 8);
        destination[3] = alpha;
    }

    private static void Mix(Span<byte> colors, int left, int right, int into, int leftWeight, int rightWeight, byte alpha)
    {
        var divisor = leftWeight + rightWeight;
        for (var channel = 0; channel < 3; channel++)
        {
            colors[into + channel] = (byte)((leftWeight * colors[left + channel] + rightWeight * colors[right + channel]) / divisor);
        }

        colors[into + 3] = alpha;
    }

    private static void BlitIndices(ReadOnlySpan<byte> colors, uint bits, int bitCount, int x0, int y0, int width, int height, byte[] output, ReadOnlySpan<byte> alpha = default)
    {
        var mask = (1u << bitCount) - 1u;
        for (var py = 0; py < 4; py++)
        {
            for (var px = 0; px < 4; px++)
            {
                var code = (int)(bits & mask);
                bits >>= bitCount;
                var x = x0 + px;
                var y = y0 + py;
                if (x >= width || y >= height)
                {
                    continue;
                }

                var pixel = (y * width + x) * 4;
                var source = code * 4;
                output[pixel] = colors[source];
                output[pixel + 1] = colors[source + 1];
                output[pixel + 2] = colors[source + 2];
                if (alpha.Length == 16)
                {
                    output[pixel + 3] = alpha[py * 4 + px];
                }
                else
                {
                    output[pixel + 3] = colors[source + 3];
                }
            }
        }
    }
}
