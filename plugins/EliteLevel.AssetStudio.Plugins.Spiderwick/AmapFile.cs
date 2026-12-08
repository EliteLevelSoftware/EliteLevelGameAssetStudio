using System.Buffers.Binary;
using System.Text;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>One AMAP object: its type hash and (key hash, value hash) pairs.</summary>
internal sealed record AmapObject(uint Type, IReadOnlyList<(uint Key, uint Value)> Fields)
{
    public uint? Get(uint key)
    {
        foreach (var (k, v) in Fields)
        {
            if (k == key)
            {
                return v;
            }
        }

        return null;
    }
}

/// <summary>
/// AMAP (version 1), the table that names a level's objects and links them. Layout:
/// <list type="bullet">
/// <item>0x08 offset of the name table: u32 count, then (hash, string offset) pairs</item>
/// <item>0x0C offset of the object table: u32 count, then (hash, record offset) pairs</item>
/// <item>a record is u32 type, u32 count, then count × (key hash, value hash)</item>
/// </list>
/// Hashes are the same ones the AWAD tables of contents use, so a character record
/// (type 0x007397FD) says which NM40 mesh, aniz skeleton and textures belong to it, and an
/// animation record (type 0x4316D58F) says which adat holds the clip it names.
/// </summary>
internal static class AmapFile
{
    public const uint CharacterType = 0x007397FD;
    public const uint AnimationType = 0x4316D58F;
    public const uint MeshKey = 0x00010552;
    public const uint AnimKey = 0x0009BEC3;
    public const uint TextureKey = 0x2C0E5B36;

    public static bool IsAmap(ReadOnlySpan<byte> data) => data.Length >= 16 && data[..4].SequenceEqual("AMAP"u8);

    public static (Dictionary<uint, string> Names, Dictionary<uint, AmapObject> Objects) Read(ReadOnlySpan<byte> data)
    {
        if (!IsAmap(data))
        {
            throw new InvalidDataException("Not an AMAP table.");
        }

        var names = new Dictionary<uint, string>();
        var objects = new Dictionary<uint, AmapObject>();
        var namesAt = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        var objectsAt = BinaryPrimitives.ReadInt32LittleEndian(data[12..]);
        var count = Count(data, namesAt, 8);
        for (var i = 0; i < count; i++)
        {
            var hash = BinaryPrimitives.ReadUInt32LittleEndian(data[(namesAt + 4 + (i * 8))..]);
            var at = BinaryPrimitives.ReadInt32LittleEndian(data[(namesAt + 8 + (i * 8))..]);
            if (at <= 0 || at >= data.Length)
            {
                continue;
            }

            var end = data[at..].IndexOf((byte)0);
            var text = Encoding.Latin1.GetString(end < 0 ? data[at..] : data.Slice(at, end));
            names.TryAdd(hash, text);
        }

        count = Count(data, objectsAt, 8);
        for (var i = 0; i < count; i++)
        {
            var hash = BinaryPrimitives.ReadUInt32LittleEndian(data[(objectsAt + 4 + (i * 8))..]);
            var at = BinaryPrimitives.ReadInt32LittleEndian(data[(objectsAt + 8 + (i * 8))..]);
            if (at <= 0 || at + 8 > data.Length)
            {
                continue;
            }

            var type = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
            var fields = BinaryPrimitives.ReadInt32LittleEndian(data[(at + 4)..]);
            if (fields < 0 || at + 8 + ((long)fields * 8) > data.Length)
            {
                continue;
            }

            var pairs = new (uint, uint)[fields];
            for (var k = 0; k < fields; k++)
            {
                pairs[k] = (BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 8 + (k * 8))..]),
                            BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 12 + (k * 8))..]));
            }

            objects.TryAdd(hash, new AmapObject(type, pairs));
        }

        return (names, objects);
    }

    private static int Count(ReadOnlySpan<byte> data, int at, int stride)
    {
        if (at <= 0 || at + 4 > data.Length)
        {
            return 0;
        }

        var count = BinaryPrimitives.ReadInt32LittleEndian(data[at..]);
        return count < 0 || at + 4 + ((long)count * stride) > data.Length ? 0 : count;
    }

    /// <summary>Builds a table. Used by tests to make fixtures.</summary>
    public static byte[] Build(IReadOnlyList<(uint Hash, string Name)> names, IReadOnlyList<(uint Hash, uint Type, (uint Key, uint Value)[] Fields)> objects)
    {
        var namesAt = 0x10;
        var stringsAt = namesAt + 4 + (names.Count * 8);
        var strings = new List<byte>();
        var stringOffsets = new int[names.Count];
        for (var i = 0; i < names.Count; i++)
        {
            stringOffsets[i] = stringsAt + strings.Count;
            strings.AddRange(Encoding.Latin1.GetBytes(names[i].Name));
            strings.Add(0);
        }

        var objectsAt = (stringsAt + strings.Count + 3) & ~3;
        var recordsAt = objectsAt + 4 + (objects.Count * 8);
        var size = recordsAt + objects.Sum(item => 8 + (item.Fields.Length * 8));
        var output = new byte[size];
        "AMAP"u8.CopyTo(output);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(8), namesAt);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(12), objectsAt);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(namesAt), names.Count);
        for (var i = 0; i < names.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(namesAt + 4 + (i * 8)), names[i].Hash);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(namesAt + 8 + (i * 8)), stringOffsets[i]);
        }

        strings.CopyTo(output, stringsAt);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(objectsAt), objects.Count);
        var at = recordsAt;
        for (var i = 0; i < objects.Count; i++)
        {
            var (hash, type, fields) = objects[i];
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(objectsAt + 4 + (i * 8)), hash);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(objectsAt + 8 + (i * 8)), at);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at), type);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(at + 4), fields.Length);
            for (var k = 0; k < fields.Length; k++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at + 8 + (k * 8)), fields[k].Key);
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at + 12 + (k * 8)), fields[k].Value);
            }

            at += 8 + (fields.Length * 8);
        }

        return output;
    }
}
