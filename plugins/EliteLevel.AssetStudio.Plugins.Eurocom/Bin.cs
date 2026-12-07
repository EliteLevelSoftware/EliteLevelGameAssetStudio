using System.Buffers.Binary;
using System.Text;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

internal readonly ref struct Bin
{
    public Bin(ReadOnlySpan<byte> data, bool bigEndian = false)
    {
        Data = data;
        BigEndian = bigEndian;
    }

    public ReadOnlySpan<byte> Data { get; }

    public bool BigEndian { get; }

    public int Length => Data.Length;

    public byte U8(int offset) => Data[Check(offset, 1)];

    public ushort U16(int offset)
    {
        var span = Data.Slice(Check(offset, 2), 2);
        return BigEndian ? BinaryPrimitives.ReadUInt16BigEndian(span) : BinaryPrimitives.ReadUInt16LittleEndian(span);
    }

    public short I16(int offset) => unchecked((short)U16(offset));

    public uint U32(int offset)
    {
        var span = Data.Slice(Check(offset, 4), 4);
        return BigEndian ? BinaryPrimitives.ReadUInt32BigEndian(span) : BinaryPrimitives.ReadUInt32LittleEndian(span);
    }

    public int I32(int offset) => unchecked((int)U32(offset));

    public float F32(int offset)
    {
        var span = Data.Slice(Check(offset, 4), 4);
        return BigEndian ? BinaryPrimitives.ReadSingleBigEndian(span) : BinaryPrimitives.ReadSingleLittleEndian(span);
    }

    public int Rel(int field) => field + I32(field);

    public static Bin Detect(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            throw new InvalidDataException("The buffer is shorter than a header.");
        }

        return new Bin(data, data[0] == 0);
    }

    private int Check(int offset, int size)
    {
        if (offset < 0 || size < 0 || offset > Data.Length - size)
        {
            throw new InvalidDataException($"Read at 0x{offset:X} is outside the file ({Data.Length} bytes).");
        }

        return offset;
    }
}

internal static class Names
{
    public static string StripDrive(string path)
    {
        var slash = path.Replace('\\', '/');
        if (slash.Length >= 2 && slash[1] == ':')
        {
            slash = slash[2..].TrimStart('/');
        }

        return slash;
    }

    public static string DisplayHash(uint hash, IReadOnlyDictionary<uint, string>? names)
    {
        if (names is not null && names.TryGetValue(hash, out var name))
        {
            return name.StartsWith("HT_", StringComparison.OrdinalIgnoreCase) ? name[3..] : name;
        }

        return hash.ToString("x8");
    }

    public static Dictionary<uint, string> ParseHashHeader(string text)
    {
        var map = new Dictionary<uint, string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("#define ", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || !parts[2].StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (uint.TryParse(parts[2].AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out var hash))
            {
                map[hash] = parts[1];
            }
        }

        return map;
    }

    public static void UnscrambleV7(Span<byte> stored, int sortedIndex)
    {
        for (var j = 0; j < stored.Length; j++)
        {
            stored[j] = unchecked((byte)(stored[j] + 0x16 - sortedIndex - j));
            if (stored[j] == 0)
            {
                break;
            }
        }
    }

    public static void ScrambleV7(Span<byte> plain, int sortedIndex)
    {
        for (var j = 0; j < plain.Length; j++)
        {
            plain[j] = unchecked((byte)(plain[j] - 0x16 + sortedIndex + j));
        }
    }

    public static void UnscrambleV10(Span<byte> stored, int sortedIndex)
    {
        for (var j = 0; j < stored.Length; j++)
        {
            stored[j] = unchecked((byte)(stored[j] - 0x6a - 4 * sortedIndex - 4 * j));
            if (stored[j] == 0)
            {
                break;
            }
        }
    }

    public static string DecodeName(ReadOnlySpan<byte> stored, int sortedIndex, int version)
    {
        var copy = stored.ToArray();
        if (version >= 10)
        {
            UnscrambleV10(copy, sortedIndex);
        }
        else if (version >= 7)
        {
            UnscrambleV7(copy, sortedIndex);
        }

        var end = Array.IndexOf(copy, (byte)0);
        if (end < 0)
        {
            end = copy.Length;
        }

        return Encoding.UTF8.GetString(copy, 0, end);
    }
}
