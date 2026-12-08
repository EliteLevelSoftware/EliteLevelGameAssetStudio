using System.Buffers.Binary;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

/// <summary>One packed resource in an Xbox 360 EDB.</summary>
public sealed record XenonResource(int List, int Index, uint Tag, uint Hash, int Offset, int StoredSize, int DecodedSize)
{
    /// <summary>The top byte of the hash names the resource kind (0xC2 textures, 0xC4 entities, ...).</summary>
    public byte Kind => (byte)(Hash >> 24);
}

/// <summary>
/// The Xbox 360 At World's End EDB: a big-endian GEOM header (version 0x27A0) with lists of
/// (count, relative pointer) at 0x28..0xA0. Each list holds 28-byte records of tag, hash, 0, sequence,
/// file offset, stored size and decoded size; a decoded size of 0 means the bytes are stored as is.
/// Most resources are EDL-compressed. A decoded resource starts with a 0x24-byte header whose type byte
/// is at 0x03 and whose relocation table sits at 0x20 plus the word at 0x20.
/// </summary>
public static class XenonEdb
{
    public const uint Version = 0x27A0;
    public const byte TextureKind = 0xC2;
    public const byte MaterialKind = 0xC3;
    public const byte EntityKind = 0xC4;
    public const byte SkinKind = 0xC5;
    public const byte ClipKind = 0xC6;

    private const int FirstList = 0x28;
    private const int EndList = 0xA0;
    private const int NameList = 0x30;
    private const int RecordSize = 28;

    public static bool IsXenonEdb(ReadOnlySpan<byte> data) =>
        data.Length >= EndList && data[0] == (byte)'G' && data[1] == (byte)'E' && data[2] == (byte)'O' && data[3] == (byte)'M'
            && BinaryPrimitives.ReadUInt32BigEndian(data[8..]) == Version;

    /// <summary>How many leading bytes hold the header and every resource list.</summary>
    public static int TableExtent(ReadOnlySpan<byte> head)
    {
        var extent = EndList;
        for (var list = FirstList; list < EndList; list += 8)
        {
            var count = BinaryPrimitives.ReadInt32BigEndian(head[list..]);
            var table = list + 4 + BinaryPrimitives.ReadInt32BigEndian(head[(list + 4)..]);
            if (list != NameList && count > 0 && table > 0)
            {
                extent = (int)Math.Max(extent, Math.Min(int.MaxValue, table + ((long)count * RecordSize)));
            }
        }

        return extent;
    }

    public static List<XenonResource> ReadTable(ReadOnlySpan<byte> data) => ReadTable(data, data.Length);

    /// <summary>Reads the lists from the leading bytes of a file of <paramref name="fileLength"/> bytes.</summary>
    public static List<XenonResource> ReadTable(ReadOnlySpan<byte> data, long fileLength)
    {
        if (!IsXenonEdb(data))
        {
            throw new InvalidDataException("This is not an Xbox 360 resource EDB.");
        }

        var resources = new List<XenonResource>();
        for (var list = FirstList; list < EndList; list += 8)
        {
            if (list == NameList)
            {
                continue;
            }

            var count = BinaryPrimitives.ReadInt32BigEndian(data[list..]);
            var table = list + 4 + BinaryPrimitives.ReadInt32BigEndian(data[(list + 4)..]);
            if (count == 0)
            {
                continue;
            }

            if (count < 0 || table < EndList || (long)table + ((long)count * RecordSize) > Math.Min(data.Length, fileLength))
            {
                throw new InvalidDataException($"EDB list at 0x{list:X2} points outside the file.");
            }

            for (var i = 0; i < count; i++)
            {
                var record = data.Slice(table + (i * RecordSize), RecordSize);
                var offset = BinaryPrimitives.ReadInt32BigEndian(record[16..]);
                var stored = BinaryPrimitives.ReadInt32BigEndian(record[20..]);
                var decoded = BinaryPrimitives.ReadInt32BigEndian(record[24..]);
                if (offset < 0 || stored < 0 || (long)offset + stored > fileLength)
                {
                    throw new InvalidDataException($"EDB resource {i} of list 0x{list:X2} points outside the file.");
                }

                resources.Add(new XenonResource(list, i, BinaryPrimitives.ReadUInt32BigEndian(record),
                    BinaryPrimitives.ReadUInt32BigEndian(record[4..]), offset, stored, decoded));
            }
        }

        return resources;
    }

    public static byte[] Load(ReadOnlySpan<byte> data, XenonResource resource)
    {
        var stored = data.Slice(resource.Offset, resource.StoredSize);
        return Edl.IsBlock(stored) ? Edl.Decode(stored) : stored.ToArray();
    }

    public static string KindName(byte kind) => kind switch
    {
        TextureKind => "texture",
        MaterialKind => "material",
        EntityKind => "entity",
        SkinKind => "animskin",
        0xC6 or 0x86 => "animation",
        0xC7 or 0x87 => "script",
        0xC8 => "particle",
        0xCA => "scene",
        0xCF => "section",
        _ => $"type-{kind:x2}"
    };

    internal static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

    internal static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);

    internal static float F32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleBigEndian(data[offset..]);

    /// <summary>The end of a decoded resource's relocation table, aligned to 16: where its GPU data starts.</summary>
    internal static int RelocationEnd(ReadOnlySpan<byte> resource, out int table)
    {
        table = 0x20 + (int)U32(resource, 0x20);
        if (table < 0x24 || table + 4 > resource.Length)
        {
            throw new InvalidDataException("Resource relocation table is outside the resource.");
        }

        var entries = U16(resource, table) + U16(resource, table + 2);
        return (table + 4 + (entries * 8) + 15) & ~15;
    }
}
