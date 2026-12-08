namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>
/// Decoder for the compressed "pb" textures (format 0). The pixels are a PS2 IPU intra stream:
/// MPEG-1/2 style macroblocks of four 8×8 luma blocks and one Cb and one Cr block (4:2:0),
/// starting right at the first byte and ending with the 00 00 01 B0 end code.
/// <list type="bullet">
/// <item>Each macroblock: address increment "1" (not before the first), macroblock type "1"
/// (intra) or "01" (intra with a new 5-bit quantiser code), no DCT type bit</item>
/// <item>DC: Table B.12/B.13 sizes, 8-bit precision, predictors run across the whole image</item>
/// <item>AC: Table B.14, zig-zag scan, linear quantiser scale (2 × code), the default intra matrix</item>
/// <item>Macroblocks run down the columns: top to bottom, then left to right</item>
/// <item>Alpha comes from the IPU colour conversion threshold: near-black pixels are transparent</item>
/// </list>
/// The VLC tables are the standard ones from ISO/IEC 11172-2 Annex B.
/// </summary>
internal static class IpuTexture
{
    /// <summary>Pixels whose R, G and B are all below this are transparent (IPU TH0).</summary>
    public const int AlphaThreshold = 8;

    private static readonly (int Code, int Length)[] DcLuma =
        [(4, 3), (0, 2), (1, 2), (5, 3), (6, 3), (14, 4), (30, 5), (62, 6), (126, 7), (254, 8), (510, 9), (511, 9)];

    private static readonly (int Code, int Length)[] DcChroma =
        [(0, 2), (1, 2), (2, 2), (6, 3), (14, 4), (30, 5), (62, 6), (126, 7), (254, 8), (510, 9), (1022, 10), (1023, 10)];

    // Table B.14: (code, length, run, level). Escape is 000001 and end of block is 10.
    private static readonly (int Code, int Length, int Run, int Level)[] Ac =
    [
        (3, 2, 0, 1), (4, 4, 0, 2), (5, 5, 0, 3), (6, 7, 0, 4), (38, 8, 0, 5), (33, 8, 0, 6),
        (10, 10, 0, 7), (29, 12, 0, 8), (24, 12, 0, 9), (19, 12, 0, 10), (16, 12, 0, 11), (26, 13, 0, 12),
        (25, 13, 0, 13), (24, 13, 0, 14), (23, 13, 0, 15), (31, 14, 0, 16), (30, 14, 0, 17), (29, 14, 0, 18),
        (28, 14, 0, 19), (27, 14, 0, 20), (26, 14, 0, 21), (25, 14, 0, 22), (24, 14, 0, 23), (23, 14, 0, 24),
        (22, 14, 0, 25), (21, 14, 0, 26), (20, 14, 0, 27), (19, 14, 0, 28), (18, 14, 0, 29), (17, 14, 0, 30),
        (16, 14, 0, 31), (24, 15, 0, 32), (23, 15, 0, 33), (22, 15, 0, 34), (21, 15, 0, 35), (20, 15, 0, 36),
        (19, 15, 0, 37), (18, 15, 0, 38), (17, 15, 0, 39), (16, 15, 0, 40), (3, 3, 1, 1), (6, 6, 1, 2),
        (37, 8, 1, 3), (12, 10, 1, 4), (27, 12, 1, 5), (22, 13, 1, 6), (21, 13, 1, 7), (31, 15, 1, 8),
        (30, 15, 1, 9), (29, 15, 1, 10), (28, 15, 1, 11), (27, 15, 1, 12), (26, 15, 1, 13), (25, 15, 1, 14),
        (19, 16, 1, 15), (18, 16, 1, 16), (17, 16, 1, 17), (16, 16, 1, 18), (5, 4, 2, 1), (4, 7, 2, 2),
        (11, 10, 2, 3), (20, 12, 2, 4), (20, 13, 2, 5), (7, 5, 3, 1), (36, 8, 3, 2), (28, 12, 3, 3),
        (19, 13, 3, 4), (6, 5, 4, 1), (15, 10, 4, 2), (18, 12, 4, 3), (7, 6, 5, 1), (9, 10, 5, 2),
        (18, 13, 5, 3), (5, 6, 6, 1), (30, 12, 6, 2), (20, 16, 6, 3), (4, 6, 7, 1), (21, 12, 7, 2),
        (7, 7, 8, 1), (17, 12, 8, 2), (5, 7, 9, 1), (17, 13, 9, 2), (39, 8, 10, 1), (16, 13, 10, 2),
        (35, 8, 11, 1), (26, 16, 11, 2), (34, 8, 12, 1), (25, 16, 12, 2), (32, 8, 13, 1), (24, 16, 13, 2),
        (14, 10, 14, 1), (23, 16, 14, 2), (13, 10, 15, 1), (22, 16, 15, 2), (8, 10, 16, 1), (21, 16, 16, 2),
        (31, 12, 17, 1), (26, 12, 18, 1), (25, 12, 19, 1), (23, 12, 20, 1), (22, 12, 21, 1), (31, 13, 22, 1),
        (30, 13, 23, 1), (29, 13, 24, 1), (28, 13, 25, 1), (27, 13, 26, 1), (31, 16, 27, 1), (30, 16, 28, 1),
        (29, 16, 29, 1), (28, 16, 30, 1), (27, 16, 31, 1),
    ];

    private static readonly int[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63
    ];

    private static readonly int[] IntraMatrix = [8, 16, 19, 22, 26, 27, 29, 34, 16, 16, 22, 24, 27, 29, 34, 37, 19, 22, 26, 27, 29, 34, 34, 38, 22, 22, 26, 27, 29, 34, 37, 40, 22, 26, 27, 29, 32, 35, 40, 48, 26, 27, 29, 32, 35, 40, 48, 58, 26, 27, 29, 34, 38, 46, 56, 69, 27, 29, 35, 38, 46, 56, 69, 83];

    private static readonly Dictionary<int, (int Run, int Level)> AcLookup = BuildLookup();

    private static readonly float[] Cosines = BuildCosines();

    private static Dictionary<int, (int Run, int Level)> BuildLookup()
    {
        var lookup = new Dictionary<int, (int Run, int Level)>();
        foreach (var (code, length, run, level) in Ac)
        {
            lookup[(length << 16) | code] = (run, level);
        }

        return lookup;
    }

    private static float[] BuildCosines()
    {
        var table = new float[64];
        for (var k = 0; k < 8; k++)
        {
            var scale = k == 0 ? Math.Sqrt(1.0 / 8) : Math.Sqrt(2.0 / 8);
            for (var n = 0; n < 8; n++)
            {
                table[(k * 8) + n] = (float)(scale * Math.Cos(((2 * n) + 1) * k * Math.PI / 16));
            }
        }

        return table;
    }

    /// <summary>True when the stream ends with the IPU end code.</summary>
    public static bool HasEndCode(ReadOnlySpan<byte> stream)
    {
        for (var i = stream.Length - 4; i >= Math.Max(0, stream.Length - 20); i--)
        {
            if (stream[i] == 0 && stream[i + 1] == 0 && stream[i + 2] == 1 && stream[i + 3] == 0xB0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Decodes the stream to RGBA (R, G, B, A bytes per pixel).</summary>
    public static byte[] Decode(ReadOnlySpan<byte> stream, int width, int height)
    {
        if (width % 16 != 0 || height % 16 != 0)
        {
            throw new InvalidDataException($"A compressed texture must be a multiple of 16 pixels, not {width}x{height}.");
        }

        var reader = new BitReader(stream);
        var rgba = new byte[width * height * 4];
        int[] predictors = [128, 128, 128];
        Span<float> blocks = stackalloc float[6 * 64];
        var coefficients = new int[64];
        var code = 1;
        var macroblocks = (width / 16) * (height / 16);
        for (var m = 0; m < macroblocks; m++)
        {
            if (m > 0 && reader.Bit() != 1)
            {
                throw new InvalidDataException($"Bad macroblock address at macroblock {m}.");
            }

            if (reader.Bit() == 0)
            {
                if (reader.Bit() != 1)
                {
                    throw new InvalidDataException($"Bad macroblock type at macroblock {m}.");
                }

                code = reader.Bits(5);
            }

            for (var b = 0; b < 6; b++)
            {
                var component = b < 4 ? 0 : b - 3;
                ReadBlock(ref reader, component, predictors, code * 2, coefficients);
                Idct(coefficients, blocks.Slice(b * 64, 64));
            }

            WriteMacroblock(blocks, rgba, width, (m / (height / 16)) * 16, (m % (height / 16)) * 16);
        }

        return rgba;
    }

    private static void ReadBlock(ref BitReader reader, int component, scoped Span<int> predictors, int scale, scoped Span<int> output)
    {
        output.Clear();
        var size = ReadDc(ref reader, component == 0 ? DcLuma : DcChroma);
        if (size > 0)
        {
            var diff = reader.Bits(size);
            if ((diff >> (size - 1)) == 0)
            {
                diff -= (1 << size) - 1;
            }

            predictors[component] += diff;
        }

        output[0] = predictors[component] * 8;
        var index = 0;
        while (true)
        {
            int run, level;
            var (kind, entry) = ReadAc(ref reader);
            if (kind == 1)
            {
                break;
            }

            if (kind == 2)
            {
                run = reader.Bits(6);
                level = reader.Bits(12);
                if (level >= 2048)
                {
                    level -= 4096;
                }
            }
            else
            {
                (run, level) = entry;
                if (reader.Bit() == 1)
                {
                    level = -level;
                }
            }

            index += run + 1;
            if (index > 63)
            {
                throw new InvalidDataException("A block has more than 64 coefficients.");
            }

            var at = ZigZag[index];
            output[at] = level * scale * IntraMatrix[at] / 16;
        }
    }

    private static int ReadDc(ref BitReader reader, (int Code, int Length)[] table)
    {
        var code = 0;
        for (var length = 1; length <= 10; length++)
        {
            code = (code << 1) | reader.Bit();
            for (var i = 0; i < table.Length; i++)
            {
                if (table[i].Length == length && table[i].Code == code)
                {
                    return i;
                }
            }
        }

        throw new InvalidDataException("Bad DC size code.");
    }

    /// <summary>0 is a coefficient, 1 is the end of block, 2 is an escape.</summary>
    private static (int Kind, (int Run, int Level) Entry) ReadAc(ref BitReader reader)
    {
        var code = 0;
        for (var length = 1; length <= 16; length++)
        {
            code = (code << 1) | reader.Bit();
            if (length == 2 && code == 2)
            {
                return (1, default);
            }

            if (length == 6 && code == 1)
            {
                return (2, default);
            }

            if (AcLookup.TryGetValue((length << 16) | code, out var entry))
            {
                return (0, entry);
            }
        }

        throw new InvalidDataException("Bad AC code.");
    }

    private static void Idct(ReadOnlySpan<int> input, Span<float> output)
    {
        Span<float> temp = stackalloc float[64];
        for (var k = 0; k < 8; k++)
        {
            for (var x = 0; x < 8; x++)
            {
                var sum = 0f;
                for (var j = 0; j < 8; j++)
                {
                    sum += input[(k * 8) + j] * Cosines[(j * 8) + x];
                }

                temp[(k * 8) + x] = sum;
            }
        }

        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var sum = 0f;
                for (var k = 0; k < 8; k++)
                {
                    sum += Cosines[(k * 8) + y] * temp[(k * 8) + x];
                }

                output[(y * 8) + x] = sum;
            }
        }
    }

    private static void WriteMacroblock(ReadOnlySpan<float> blocks, byte[] rgba, int width, int left, int top)
    {
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                var luma = blocks[((((y >> 3) * 2) + (x >> 3)) * 64) + ((y & 7) * 8) + (x & 7)];
                var chroma = ((y >> 1) * 8) + (x >> 1);
                var cb = blocks[(4 * 64) + chroma] - 128f;
                var cr = blocks[(5 * 64) + chroma] - 128f;
                var r = Clamp(luma + (1.402f * cr));
                var g = Clamp(luma - (0.344136f * cb) - (0.714136f * cr));
                var b = Clamp(luma + (1.772f * cb));
                var at = (((top + y) * width) + left + x) * 4;
                var transparent = r < AlphaThreshold && g < AlphaThreshold && b < AlphaThreshold;
                rgba[at] = r;
                rgba[at + 1] = g;
                rgba[at + 2] = b;
                rgba[at + 3] = transparent ? (byte)0 : (byte)255;
            }
        }
    }

    private static byte Clamp(float value) => (byte)Math.Clamp((int)MathF.Round(value), 0, 255);

    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public int Bit()
        {
            if ((_position >> 3) >= _data.Length)
            {
                throw new InvalidDataException("The compressed texture ended early.");
            }

            var value = (_data[_position >> 3] >> (7 - (_position & 7))) & 1;
            _position++;
            return value;
        }

        public int Bits(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++)
            {
                value = (value << 1) | Bit();
            }

            return value;
        }
    }
}
