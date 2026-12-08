using System.Buffers.Binary;
using System.Numerics;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>
/// adat, one animation clip (version 4). Header: 0x08 size, 0x12 bone count (byte),
/// 0x14 offset of the bone table, 0x18 length in milliseconds. The bone table holds one u32
/// offset per bone (0 means the bone keeps its bind pose). A bone's block is an 8-byte header
/// (byte 1 is the translation key count, byte 2 the rotation key count), then the rotation keys,
/// then the translation keys. Every key is a u16 time in milliseconds and three s16 values.
/// <list type="bullet">
/// <item>rotation: x, y, z of a unit quaternion over 32767, w = +√(1 − x² − y² − z²), applied in
/// the bone's own frame before its bind rotation</item>
/// <item>translation: the change from the bind offset, in 1/128 of a unit</item>
/// </list>
/// The host poses bones with identity bind rotations, so each sampled pose is rebased: a bone's
/// world matrix becomes inverse(bind rotation) × animated world, then split into local parts.
/// </summary>
internal static class AdatClip
{
    public const float FramesPerSecond = 30f;
    public const float TranslationScale = 1f / 128f;

    private readonly record struct Key(int Time, float X, float Y, float Z);

    public static bool IsAdat(ReadOnlySpan<byte> data) => data.Length >= 0x20 && data[..4].SequenceEqual("adat"u8);

    public static int BoneCount(ReadOnlySpan<byte> data) => data[0x12];

    public static int DurationMs(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt32LittleEndian(data[0x18..]);

    public static AnimationClip Read(ReadOnlySpan<byte> data, string name, AnizRig rig, uint skinReference)
    {
        if (!IsAdat(data))
        {
            throw new InvalidDataException("Not an adat animation clip.");
        }

        var table = BinaryPrimitives.ReadInt32LittleEndian(data[0x14..]);
        var duration = Math.Max(0, DurationMs(data));
        var bones = Math.Min(BoneCount(data), rig.BoneCount);
        if (table <= 0 || table + (bones * 4) > data.Length)
        {
            throw new InvalidDataException("The adat bone table does not fit.");
        }

        var rotations = new Key[rig.BoneCount][];
        var translations = new Key[rig.BoneCount][];
        for (var b = 0; b < rig.BoneCount; b++)
        {
            rotations[b] = [];
            translations[b] = [];
        }

        for (var b = 0; b < bones; b++)
        {
            var block = BinaryPrimitives.ReadInt32LittleEndian(data[(table + (b * 4))..]);
            if (block <= 0 || block + 8 > data.Length)
            {
                continue;
            }

            int translationCount = data[block + 1];
            int rotationCount = data[block + 2];
            var keys = block + 8;
            if (keys + ((translationCount + rotationCount) * 8) > data.Length)
            {
                continue;
            }

            rotations[b] = ReadKeys(data, keys, rotationCount, 1f / 32767f);
            translations[b] = ReadKeys(data, keys + (rotationCount * 8), translationCount, TranslationScale);
        }

        var frames = Math.Max(1, (int)MathF.Floor(duration / 1000f * FramesPerSecond) + 1);
        var samples = new AnimationSample[rig.BoneCount][];
        for (var b = 0; b < rig.BoneCount; b++)
        {
            samples[b] = new AnimationSample[frames];
        }

        var bindLocal = new Matrix4x4[rig.BoneCount];
        var bindRotationInverse = new Matrix4x4[rig.BoneCount];
        for (var b = 0; b < rig.BoneCount; b++)
        {
            var parent = rig.Parents[b];
            if (parent >= 0 && Matrix4x4.Invert(rig.BindWorld[parent], out var parentInverse))
            {
                bindLocal[b] = rig.BindWorld[b] * parentInverse;
            }
            else
            {
                bindLocal[b] = rig.BindWorld[b];
            }

            var rotation = rig.BindWorld[b];
            rotation.Translation = Vector3.Zero;
            bindRotationInverse[b] = Matrix4x4.Transpose(rotation);
        }

        var world = new Matrix4x4[rig.BoneCount];
        var host = new Matrix4x4[rig.BoneCount];
        for (var f = 0; f < frames; f++)
        {
            var time = Math.Min(duration, f * 1000f / FramesPerSecond);
            for (var b = 0; b < rig.BoneCount; b++)
            {
                var local = bindLocal[b];
                if (rotations[b].Length > 0)
                {
                    var q = SampleRotation(rotations[b], time);
                    var offset = local.Translation;
                    local.Translation = Vector3.Zero;
                    local = Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(q)) * local;
                    local.Translation = offset;
                }

                if (translations[b].Length > 0)
                {
                    local.Translation += SampleVector(translations[b], time);
                }

                var parent = rig.Parents[b];
                world[b] = parent >= 0 ? local * world[parent] : local;
                host[b] = bindRotationInverse[b] * world[b];
                var hostLocal = host[b];
                if (parent >= 0 && Matrix4x4.Invert(host[parent], out var parentInverse))
                {
                    hostLocal = host[b] * parentInverse;
                }

                var rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(hostLocal));
                var t = hostLocal.Translation;
                samples[b][f] = new AnimationSample(new Vec3(t.X, t.Y, t.Z), new Quat(rotation.X, rotation.Y, rotation.Z, rotation.W));
            }
        }

        var tracks = new AnimationTrack[rig.BoneCount];
        for (var b = 0; b < rig.BoneCount; b++)
        {
            tracks[b] = new AnimationTrack(b, b == 0 ? "root" : $"bone{b:00}", samples[b]);
        }

        return new AnimationClip(name, frames, FramesPerSecond, false, true, tracks, skinReference);
    }

    private static Key[] ReadKeys(ReadOnlySpan<byte> data, int offset, int count, float scale)
    {
        var keys = new Key[count];
        for (var k = 0; k < count; k++)
        {
            var at = data[(offset + (k * 8))..];
            keys[k] = new Key(
                BinaryPrimitives.ReadUInt16LittleEndian(at),
                BinaryPrimitives.ReadInt16LittleEndian(at[2..]) * scale,
                BinaryPrimitives.ReadInt16LittleEndian(at[4..]) * scale,
                BinaryPrimitives.ReadInt16LittleEndian(at[6..]) * scale);
        }

        return keys;
    }

    private static (Key A, Key B, float T) Bracket(Key[] keys, float time)
    {
        if (time <= keys[0].Time || keys.Length == 1)
        {
            return (keys[0], keys[0], 0);
        }

        for (var k = 0; k + 1 < keys.Length; k++)
        {
            if (time <= keys[k + 1].Time)
            {
                var span = Math.Max(1, keys[k + 1].Time - keys[k].Time);
                return (keys[k], keys[k + 1], Math.Clamp((time - keys[k].Time) / span, 0f, 1f));
            }
        }

        return (keys[^1], keys[^1], 0);
    }

    private static Vector3 SampleVector(Key[] keys, float time)
    {
        var (a, b, t) = Bracket(keys, time);
        return Vector3.Lerp(new Vector3(a.X, a.Y, a.Z), new Vector3(b.X, b.Y, b.Z), t);
    }

    private static Quaternion SampleRotation(Key[] keys, float time)
    {
        var (a, b, t) = Bracket(keys, time);
        return Quaternion.Slerp(ToQuaternion(a), ToQuaternion(b), t);
    }

    internal static Quaternion ToQuaternion(float x, float y, float z) =>
        new(x, y, z, MathF.Sqrt(MathF.Max(0f, 1f - (x * x) - (y * y) - (z * z))));

    private static Quaternion ToQuaternion(Key key) => ToQuaternion(key.X, key.Y, key.Z);

    /// <summary>Builds a clip. Used by tests to make fixtures.</summary>
    public static byte[] Build(int boneCount, int durationMs, IReadOnlyDictionary<int, ((int Time, short X, short Y, short Z)[] Rotations, (int Time, short X, short Y, short Z)[] Translations)> tracks)
    {
        const int table = 0x20;
        var blocks = new List<byte>();
        var offsets = new int[boneCount];
        var first = table + (boneCount * 4);
        foreach (var (bone, (rotationKeys, translationKeys)) in tracks.OrderBy(pair => pair.Key))
        {
            offsets[bone] = first + blocks.Count;
            var header = new byte[8];
            header[1] = (byte)translationKeys.Length;
            header[2] = (byte)rotationKeys.Length;
            blocks.AddRange(header);
            foreach (var key in rotationKeys.Concat(translationKeys))
            {
                var bytes = new byte[8];
                BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)key.Time);
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2), key.X);
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(4), key.Y);
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(6), key.Z);
                blocks.AddRange(bytes);
            }
        }

        var output = new byte[first + blocks.Count];
        "adat"u8.CopyTo(output);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), 4);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(8), output.Length);
        output[0x12] = (byte)boneCount;
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0x14), table);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0x18), durationMs);
        for (var b = 0; b < boneCount; b++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(table + (b * 4)), offsets[b]);
        }

        blocks.CopyTo(output, first);
        return output;
    }
}
