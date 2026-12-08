using System.Buffers.Binary;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>One asset in an AWAD archive. Names are stored only as hashes.</summary>
internal sealed record AwadEntry(uint NameHash, uint TypeHash, int Offset, int Size);

/// <summary>
/// AWAD, the archive inside a .ZWD: "AWAD", version 1, entry count, then a table of
/// (name hash, pointer to a type record) and a table of (type hash, data offset).
/// Sizes are the gaps between sorted data offsets; the last entry runs to the end.
/// </summary>
internal static class AwadArchive
{
    public static bool IsAwad(ReadOnlySpan<byte> data) => data.Length >= 12 && data[..4].SequenceEqual("AWAD"u8);

    /// <summary>The bytes needed to read the table of contents of an AWAD with <paramref name="count"/> entries.</summary>
    public static int TocSize(int count) => 12 + (count * 16);

    public static int ReadCount(ReadOnlySpan<byte> data)
    {
        if (!IsAwad(data))
        {
            throw new InvalidDataException("Not an AWAD archive.");
        }

        var count = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        if (count < 0 || count > 200_000)
        {
            throw new InvalidDataException($"AWAD entry count {count} is out of range.");
        }

        return count;
    }

    /// <param name="toc">At least <see cref="TocSize"/> bytes from the start of the archive.</param>
    /// <param name="totalSize">The full archive size, which bounds the last entry.</param>
    public static IReadOnlyList<AwadEntry> ReadEntries(ReadOnlySpan<byte> toc, int totalSize)
    {
        var count = ReadCount(toc);
        if (toc.Length < TocSize(count))
        {
            throw new InvalidDataException("The AWAD table of contents is cut short.");
        }

        var raw = new (uint Name, uint Type, int Offset)[count];
        for (var i = 0; i < count; i++)
        {
            var name = BinaryPrimitives.ReadUInt32LittleEndian(toc[(12 + (i * 8))..]);
            var pointer = BinaryPrimitives.ReadInt32LittleEndian(toc[(16 + (i * 8))..]);
            if (pointer < 12 || pointer + 8 > toc.Length)
            {
                throw new InvalidDataException($"AWAD entry {i} points outside the table.");
            }

            var type = BinaryPrimitives.ReadUInt32LittleEndian(toc[pointer..]);
            var offset = BinaryPrimitives.ReadInt32LittleEndian(toc[(pointer + 4)..]);
            if (offset < 0 || offset > totalSize)
            {
                throw new InvalidDataException($"AWAD entry {i} data offset 0x{offset:X} is outside the archive.");
            }

            raw[i] = (name, type, offset);
        }

        var ends = raw.Select(item => item.Offset).Append(totalSize).Distinct().Order().ToArray();
        var entries = new List<AwadEntry>(count);
        foreach (var (name, type, offset) in raw)
        {
            var next = Array.BinarySearch(ends, offset) + 1;
            entries.Add(new AwadEntry(name, type, offset, ends[next] - offset));
        }

        return entries;
    }

    /// <summary>Builds an archive. Used by tests to make fixtures.</summary>
    public static byte[] Build(IReadOnlyList<(uint Name, uint Type, byte[] Data)> items)
    {
        var count = items.Count;
        var dataStart = Align(TocSize(count), 0x40);
        var offsets = new int[count];
        var position = dataStart;
        for (var i = 0; i < count; i++)
        {
            offsets[i] = position;
            position = Align(position + items[i].Data.Length, 0x10);
        }

        var output = new byte[position];
        "AWAD"u8.CopyTo(output);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(8), count);
        for (var i = 0; i < count; i++)
        {
            var record = 12 + (count * 8) + (i * 8);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12 + (i * 8)), items[i].Name);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(16 + (i * 8)), record);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(record), items[i].Type);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(record + 4), offsets[i]);
            items[i].Data.CopyTo(output, offsets[i]);
        }

        return output;
    }

    private static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
