using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>A character rig: bind matrices (row-vector, game space), parents and its clip names.</summary>
internal sealed record AnizRig(Matrix4x4[] BindWorld, int[] Parents, string[] ClipNames)
{
    public int BoneCount => Parents.Length;

    public Skeleton ToSkeleton()
    {
        var bones = new Bone[BoneCount];
        for (var i = 0; i < bones.Length; i++)
        {
            var world = BindWorld[i].Translation;
            var parent = Parents[i];
            var local = parent >= 0 ? world - BindWorld[parent].Translation : world;
            bones[i] = new Bone(i, parent, i == 0 ? "root" : $"bone{i:00}", new Vec3(world.X, world.Y, world.Z), new Vec3(local.X, local.Y, local.Z));
        }

        return new Skeleton(bones);
    }
}

/// <summary>
/// aniz, a character's skeleton and animation set (version 10). The "hier" section (at the
/// offset stored at 0x0C) holds the bone count at +8 and, relative to the section, the offset of
/// the matrices at +0x0C and of the parent bytes at +0x10. Each bone has three row-major 4×4
/// matrices (row vectors, translation in row 3): the inverse bind, the bind in model space, and
/// a third rotation this reader does not need. A parent byte is the parent's number plus one
/// (0 is the root). Each "anim" record (version 9) names one clip at +0x8C; the level's AMAP
/// table maps that name to the adat holding the keys.
/// </summary>
internal static class AnizSkeleton
{
    public static bool IsAniz(ReadOnlySpan<byte> data) => data.Length >= 0x40 && data[..4].SequenceEqual("aniz"u8);

    public static AnizRig Read(ReadOnlySpan<byte> data)
    {
        if (!IsAniz(data))
        {
            throw new InvalidDataException("Not an aniz animation set.");
        }

        var hier = BinaryPrimitives.ReadInt32LittleEndian(data[0x0C..]);
        if (hier <= 0 || hier + 0x18 > data.Length || !data.Slice(hier, 4).SequenceEqual("hier"u8))
        {
            throw new InvalidDataException("The aniz has no hier section.");
        }

        var count = BinaryPrimitives.ReadInt32LittleEndian(data[(hier + 8)..]);
        var matrices = hier + BinaryPrimitives.ReadInt32LittleEndian(data[(hier + 0x0C)..]);
        var parents = hier + BinaryPrimitives.ReadInt32LittleEndian(data[(hier + 0x10)..]);
        if (count is <= 0 or > 255 || matrices + (count * 192) > data.Length || parents + count > data.Length)
        {
            throw new InvalidDataException($"The aniz bone table ({count} bones) does not fit.");
        }

        var binds = new Matrix4x4[count];
        var parentOf = new int[count];
        for (var i = 0; i < count; i++)
        {
            binds[i] = ReadMatrix(data[(matrices + (i * 192) + 64)..]);
            var parent = data[parents + i] - 1;
            parentOf[i] = parent >= 0 && parent < i ? parent : -1;
        }

        return new AnizRig(binds, parentOf, ClipNames(data));
    }

    public static int BoneCount(ReadOnlySpan<byte> data)
    {
        var hier = BinaryPrimitives.ReadInt32LittleEndian(data[0x0C..]);
        return hier > 0 && hier + 12 <= data.Length ? BinaryPrimitives.ReadInt32LittleEndian(data[(hier + 8)..]) : 0;
    }

    public static string[] ClipNames(ReadOnlySpan<byte> data)
    {
        var names = new List<string>();
        ReadOnlySpan<byte> magic = [(byte)'a', (byte)'n', (byte)'i', (byte)'m', 9, 0, 0, 0];
        var offset = 0;
        while (offset < data.Length)
        {
            var found = data[offset..].IndexOf(magic);
            if (found < 0)
            {
                break;
            }

            var at = offset + found;
            if (at + 0x8C + 32 <= data.Length)
            {
                var field = data.Slice(at + 0x8C, 32);
                var end = field.IndexOf((byte)0);
                var name = Encoding.Latin1.GetString(end < 0 ? field : field[..end]);
                if (name.Length > 0)
                {
                    names.Add(name);
                }
            }

            offset = at + 8;
        }

        return names.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static Matrix4x4 ReadMatrix(ReadOnlySpan<byte> data)
    {
        Span<float> f = stackalloc float[16];
        for (var i = 0; i < 16; i++)
        {
            f[i] = BinaryPrimitives.ReadSingleLittleEndian(data[(i * 4)..]);
        }

        return new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
    }

    /// <summary>Builds an aniz with identity bind rotations. Used by tests to make fixtures.</summary>
    public static byte[] Build(IReadOnlyList<(int Parent, Vector3 BindWorld)> bones, IReadOnlyList<string> clips)
    {
        const int hier = 0x40;
        var matrices = 0x40;
        var parents = matrices + (bones.Count * 192);
        var animsAt = hier + ((parents + bones.Count + 15) & ~15);
        var output = new byte[animsAt + (clips.Count * 0x100)];
        "aniz"u8.CopyTo(output);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(4), 10);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0x0C), hier);
        "hier"u8.CopyTo(output.AsSpan(hier));
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(hier + 4), 9);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(hier + 8), bones.Count);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(hier + 0x0C), matrices);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(hier + 0x10), parents);
        for (var i = 0; i < bones.Count; i++)
        {
            var bind = Matrix4x4.CreateTranslation(bones[i].BindWorld);
            Matrix4x4.Invert(bind, out var inverse);
            Write(output.AsSpan(hier + matrices + (i * 192)), inverse);
            Write(output.AsSpan(hier + matrices + (i * 192) + 64), bind);
            Write(output.AsSpan(hier + matrices + (i * 192) + 128), Matrix4x4.Identity);
            output[hier + parents + i] = (byte)(bones[i].Parent + 1);
        }

        for (var c = 0; c < clips.Count; c++)
        {
            var at = animsAt + (c * 0x100);
            "anim"u8.CopyTo(output.AsSpan(at));
            output[at + 4] = 9;
            Encoding.Latin1.GetBytes(clips[c]).CopyTo(output.AsSpan(at + 0x8C));
        }

        return output;
    }

    private static void Write(Span<byte> span, Matrix4x4 m)
    {
        float[] values = [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
        for (var i = 0; i < 16; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(span[(i * 4)..], values[i]);
        }
    }
}
