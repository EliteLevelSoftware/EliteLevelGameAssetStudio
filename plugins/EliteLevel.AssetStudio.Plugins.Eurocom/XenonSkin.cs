using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

/// <summary>One bone of an Xbox 360 skin: parent index, bind positions and the hash clips and entities name it by.</summary>
public sealed record XenonBone(int Parent, uint Hash, Vec3 World, Vec3 Local);

/// <summary>A decoded Xbox 360 skin (animskin): the bind skeleton and the entities that wear it.</summary>
public sealed record XenonSkinData(XenonBone[] Bones, uint[] Entities)
{
    private Dictionary<uint, int>? _byHash;

    /// <summary>Skin bone index for a bone hash, or -1.</summary>
    public int IndexOf(uint hash)
    {
        _byHash ??= Bones.Select((bone, index) => (bone.Hash, index)).GroupBy(item => item.Hash).ToDictionary(group => group.Key, group => group.First().index);
        return _byHash.TryGetValue(hash, out var index) ? index : -1;
    }

    public Skeleton ToSkeleton() => new(Bones.Select((bone, index) => new Bone(index, bone.Parent, $"bone {bone.Hash:x8}", bone.World, bone.Local)).ToArray());
}

/// <summary>
/// Xbox 360 skin (animskin, type 0x0A) resources. Big-endian; fields at 0x2C.. are relative pointers (the
/// field's address plus its value). Bone count is the u16 at 0x24. 0x2C points at 32-byte world bind
/// records and 0x30 at 32-byte local bind records (quaternion xyzw, position xyz, pad; bind rotations are
/// identity). 0x34 points at 16-byte hierarchy records whose first i16 is the parent (-1 for the root,
/// parents come before children). 0x38 points at an 8-byte header followed by one 8-byte entry per bone,
/// sorted by hash: u32 hash, three bytes of a second hash, then the bone index. 0x48 counts and 0x4C
/// points at 0x50-byte records naming the entities (u32 hash at +12) that use the skin.
/// </summary>
public static class XenonSkin
{
    public static XenonSkinData Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 0x70 || data[3] != 0x0A)
        {
            throw new InvalidDataException("This resource is not a skin.");
        }

        var count = XenonEdb.U16(data, 0x24);
        var world = Pointer(data, 0x2C, count * 32);
        var local = Pointer(data, 0x30, count * 32);
        var hierarchy = Pointer(data, 0x34, count * 16);
        var hashes = Pointer(data, 0x38, 8 + (count * 8)) + 8;
        if (count == 0 || count > 0xFF)
        {
            throw new InvalidDataException($"Skin bone count {count} is not plausible.");
        }

        var hashOf = new uint[count];
        var seen = new bool[count];
        for (var i = 0; i < count; i++)
        {
            var index = data[hashes + (i * 8) + 7];
            if (index >= count || seen[index])
            {
                throw new InvalidDataException("Skin bone hash table is not a permutation of the bones.");
            }

            seen[index] = true;
            hashOf[index] = XenonEdb.U32(data, hashes + (i * 8));
        }

        var bones = new XenonBone[count];
        for (var i = 0; i < count; i++)
        {
            var parent = (short)XenonEdb.U16(data, hierarchy + (i * 16));
            if (parent >= i || parent < -1)
            {
                throw new InvalidDataException($"Skin bone {i} has parent {parent}; parents must come first.");
            }

            bones[i] = new XenonBone(parent, hashOf[i], Position(data, world + (i * 32) + 16), Position(data, local + (i * 32) + 16));
        }

        var entityCount = (int)XenonEdb.U32(data, 0x48);
        var entities = new List<uint>();
        if (entityCount is > 0 and < 0x100)
        {
            var records = Pointer(data, 0x4C, entityCount * 0x50);
            for (var i = 0; i < entityCount; i++)
            {
                var hash = XenonEdb.U32(data, records + (i * 0x50) + 12);
                if (hash >> 24 == XenonEdb.EntityKind)
                {
                    entities.Add(hash);
                }
            }
        }

        return new XenonSkinData(bones, entities.ToArray());
    }

    private static Vec3 Position(ReadOnlySpan<byte> data, int at) => new(XenonEdb.F32(data, at), XenonEdb.F32(data, at + 4), XenonEdb.F32(data, at + 8));

    internal static int Pointer(ReadOnlySpan<byte> data, int field, int size)
    {
        var target = (long)field + (int)XenonEdb.U32(data, field);
        if (target < 0 || target + size > data.Length)
        {
            throw new InvalidDataException($"Pointer at 0x{field:x} leaves the resource.");
        }

        return (int)target;
    }
}
