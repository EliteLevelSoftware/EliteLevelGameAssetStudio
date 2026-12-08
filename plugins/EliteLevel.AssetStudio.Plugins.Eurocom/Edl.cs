namespace EliteLevel.AssetStudio.Plugins.Eurocom;

/// <summary>
/// Eurocom EDL compression as used by the Xbox 360 resource EDBs. A block is "EDL", a flag byte,
/// the stored size, the decoded size, then a bit stream read least-significant bit first from
/// 32-bit words (big-endian words when flag bit 0x80 is set). Type 2 is an LZ77 variant.
/// </summary>
public static class Edl
{
    public const int HeaderSize = 12;

    public static bool IsBlock(ReadOnlySpan<byte> data) =>
        data.Length >= HeaderSize && data[0] == (byte)'E' && data[1] == (byte)'D' && data[2] == (byte)'L';

    public static byte[] Decode(ReadOnlySpan<byte> block) => Decode(block, int.MaxValue);

    /// <summary>
    /// Decodes at most <paramref name="limit"/> leading bytes (the whole block when it is shorter). A prefix
    /// needs only the start of the stored stream, so a header can be read without loading the block.
    /// </summary>
    public static byte[] Decode(ReadOnlySpan<byte> block, int limit)
    {
        if (!IsBlock(block))
        {
            throw new InvalidDataException("This is not an EDL block.");
        }

        var flags = block[3];
        var big = (flags & 0x80) != 0;
        var expected = big
            ? System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(block[8..])
            : System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(block[8..]);
        if (expected < 0 || expected > 512 << 20)
        {
            throw new InvalidDataException($"EDL decoded size {expected} is not plausible.");
        }

        return (flags & 0x0F) switch
        {
            0 => block.Slice(HeaderSize, Math.Min(Math.Min(expected, limit), block.Length - HeaderSize)).ToArray(),
            2 => DecodeLz(block[HeaderSize..], big, expected, limit),
            var type => throw new InvalidDataException($"EDL compression type {type} is not supported.")
        };
    }

    private static byte[] DecodeLz(ReadOnlySpan<byte> stream, bool big, int expected, int limit)
    {
        var output = new byte[expected];
        var written = 0;
        var bits = new BitReader(stream, big);
        while (true)
        {
            if (written >= limit)
            {
                return output[..limit];
            }

            if (bits.Take(1) == 0)
            {
                Put(output, ref written, (byte)bits.Take(8));
                continue;
            }

            int length;
            bool farDistance;
            if (bits.Take(1) != 0)
            {
                farDistance = bits.Take(1) != 0;
                length = 2;
                if (farDistance)
                {
                    length = 3;
                    if (bits.Take(1) != 0)
                    {
                        var extended = (int)bits.Take(8);
                        if (extended == 0)
                        {
                            break;
                        }

                        length = extended + 8;
                    }
                }
            }
            else
            {
                farDistance = true;
                length = 4 + (int)bits.Take(1);
                if (bits.Take(1) != 0)
                {
                    length = (2 * (length - 1)) + (int)bits.Take(1);
                    if (length == 9)
                    {
                        // A run of literal bytes.
                        var run = ((int)bits.Take(4) * 4) + 12;
                        for (var i = 0; i < run; i++)
                        {
                            Put(output, ref written, (byte)bits.Take(8));
                        }

                        continue;
                    }
                }
            }

            var high = 0;
            if (farDistance && bits.Take(1) != 0)
            {
                high = DistancePrefix(ref bits);
            }

            var distance = high + (int)bits.Take(8) + 1;
            if (written + length > output.Length)
            {
                throw new InvalidDataException("EDL stream runs past its decoded size.");
            }

            if (distance > written)
            {
                // Matches before the start of the output read as zeros.
                written += length;
                continue;
            }

            for (var i = 0; i < length; i++)
            {
                output[written] = output[written - distance];
                written++;
            }
        }

        if (written != expected)
        {
            throw new InvalidDataException($"EDL stream decoded {written} bytes, expected {expected}.");
        }

        return output;
    }

    /// <summary>The upper distance bits: a 2 to 5 bit prefix code selecting 0x100 to 0xF00.</summary>
    private static int DistancePrefix(ref BitReader bits)
    {
        var look = bits.Peek(5);
        int Bit(int n) => (int)(look >> n) & 1;
        if (Bit(1) != 0)
        {
            if (Bit(3) != 0)
            {
                bits.Take(4);
                return 0x400 + (Bit(0) * 0x200) + (Bit(2) * 0x100);
            }

            bits.Take(5);
            return 0x800 + (Bit(0) * 0x400) + (Bit(2) * 0x200) + (Bit(4) * 0x100);
        }

        if (Bit(0) != 0)
        {
            bits.Take(2);
            return 0x100;
        }

        bits.Take(3);
        return 0x200 + (Bit(2) * 0x100);
    }

    private static void Put(byte[] output, ref int written, byte value)
    {
        if (written >= output.Length)
        {
            throw new InvalidDataException("EDL stream runs past its decoded size.");
        }

        output[written++] = value;
    }

    private ref struct BitReader(ReadOnlySpan<byte> data, bool big)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;
        private ulong _buffer;
        private int _count;

        public uint Take(int count)
        {
            var value = Peek(count);
            _buffer >>= count;
            _count -= count;
            return value;
        }

        public uint Peek(int count)
        {
            while (_count < count)
            {
                if (_position >= _data.Length)
                {
                    throw new InvalidDataException("EDL stream is truncated.");
                }

                var take = Math.Min(4, _data.Length - _position);
                uint word = 0;
                for (var i = 0; i < take; i++)
                {
                    var b = (uint)_data[_position + i];
                    word |= big ? b << ((take - 1 - i) * 8) : b << (i * 8);
                }

                _position += take;
                _buffer |= (ulong)word << _count;
                _count += take * 8;
            }

            return (uint)(_buffer & ((1UL << count) - 1));
        }
    }
}
