using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

/// <summary>What a clip's header says, readable from the first few KB of the resource.</summary>
public sealed record XenonClipInfo(uint SkinReference, int Bones, int TranslatedBones, int FramesPerSecond, int Frames, int Header);

/// <summary>
/// A decoded clip in its own skin's bone order: per-frame local rotations for every bone, local translations
/// for the bones in <see cref="TranslatedBones"/>, and each clip bone's hash.
/// </summary>
public sealed record XenonClipData(XenonClipInfo Info, uint[] BoneHashes, int[] TranslatedBones, Quat[][] Rotations, Vec3[][] Translations);

/// <summary>
/// Xbox 360 animation (type 0x0B) resources. Fields at 0x34.. of the resource header: 0x34 the skin hash the
/// clip was authored on, 0x38 a pointer to the clip header, 0x40 a pointer to an 8-byte header and one 8-byte
/// bone hash entry per bone (u32 hash, three bytes, clip bone index), 0x48 a pointer to (u16 bone, u16) pairs
/// listing the bones that carry translation. The clip header holds u16 bone count, translated bone count,
/// frames per second (0 for a single-pose clip) and frame count; at +0x20 the track count and block count, then
/// one block after another: u32 descriptor offset and u32 data offset (both from header +0x24), then per track
/// a u16 first descriptor word, u16 first float and u16 start (0xFFFF in the first block; in later blocks the
/// track resumes after frame start, or 0xFFFF when the earlier block already covers it). Long clips have
/// several blocks, each aligned to 4 bytes; a track's segments in one block run up to where the next block
/// resumes it.
/// Tracks are scalar curves: x, y, z of every bone's rotation (a unit quaternion with w = +sqrt(1 - x² - y² -
/// z²)), then x, y, z of each translated bone, then scalar extras (ignored). A track's descriptor words cover
/// its frames in segments: high byte + 1 frames, low byte a mask. Mask 0 stores one float per frame; otherwise
/// one float per set bit k is the coefficient of t^k, evaluated at t = frame / frame count.
/// </summary>
public static class XenonAnimation
{
    /// <summary>How many leading decoded bytes <see cref="ReadInfo"/> usually needs.</summary>
    public const int InfoPrefix = 0x1000;

    public static bool IsClip(ReadOnlySpan<byte> data) => data.Length >= 0x50 && data[3] == 0x0B;

    /// <summary>The header fields, or null when <paramref name="data"/> is a prefix too short to hold them.</summary>
    public static XenonClipInfo? ReadInfo(ReadOnlySpan<byte> data)
    {
        if (!IsClip(data))
        {
            throw new InvalidDataException("This resource is not an animation.");
        }

        var header = 0x38L + (int)XenonEdb.U32(data, 0x38);
        if (header < 0x50 || header > 0x1000000)
        {
            throw new InvalidDataException("Animation header pointer is not plausible.");
        }

        if (header + 0x2C > data.Length)
        {
            return null;
        }

        var h = (int)header;
        return new XenonClipInfo(XenonEdb.U32(data, 0x34), XenonEdb.U16(data, h), XenonEdb.U16(data, h + 2), XenonEdb.U16(data, h + 4), XenonEdb.U16(data, h + 6), h);
    }

    public static XenonClipData Decode(ReadOnlySpan<byte> data)
    {
        var info = ReadInfo(data) ?? throw new InvalidDataException("Animation header is outside the resource.");
        var h = info.Header;
        var bones = info.Bones;
        var frames = Math.Max(1, info.Frames);
        var trackCount = XenonEdb.U16(data, h + 0x20);
        var blocks = XenonEdb.U16(data, h + 0x22);
        if (bones == 0 || bones > 0xFF || info.TranslatedBones > bones || trackCount < 3 * (bones + info.TranslatedBones) || blocks == 0 || blocks > 0x100 || frames > 0x10000)
        {
            throw new InvalidDataException($"Animation counts are not plausible ({bones} bones, {trackCount} tracks, {blocks} blocks, {frames} frames).");
        }

        var hashes = new uint[bones];
        var hashTable = XenonSkin.Pointer(data, 0x40, 8 + (bones * 8)) + 8;
        for (var i = 0; i < bones; i++)
        {
            var index = data[hashTable + (i * 8) + 7];
            if (index >= bones)
            {
                throw new InvalidDataException("Animation bone hash table names a bone past the count.");
            }

            hashes[index] = XenonEdb.U32(data, hashTable + (i * 8));
        }

        var translated = new int[info.TranslatedBones];
        var list = XenonSkin.Pointer(data, 0x48, translated.Length * 4);
        for (var i = 0; i < translated.Length; i++)
        {
            translated[i] = XenonEdb.U16(data, list + (i * 4));
            if (translated[i] >= bones)
            {
                throw new InvalidDataException("A translated bone is past the bone count.");
            }
        }

        var used = 3 * (bones + translated.Length);
        var curves = new float[used][];
        for (var i = 0; i < used; i++)
        {
            curves[i] = new float[frames];
        }

        var blockAt = new int[blocks];
        blockAt[0] = h + 0x24;
        for (var b = 1; b < blocks; b++)
        {
            // Blocks start on 4-byte boundaries (an odd track count leaves two bytes of padding).
            blockAt[b] = (blockAt[b - 1] + 8 + (trackCount * 6) + 3) & ~3;
        }

        if (blockAt[^1] + 8 + (trackCount * 6L) > data.Length)
        {
            throw new InvalidDataException("Animation block table leaves the resource.");
        }

        for (var b = 0; b < blocks; b++)
        {
            var words = h + 0x24 + (int)XenonEdb.U32(data, blockAt[b]);
            var floats = h + 0x24 + (int)XenonEdb.U32(data, blockAt[b] + 4);
            for (var track = 0; track < used; track++)
            {
                var entry = blockAt[b] + 8 + (track * 6);
                var start = XenonEdb.U16(data, entry + 4);
                if (b > 0 && start == 0xFFFF)
                {
                    continue;
                }

                // A block covers the track until the next block that resumes it (the last segment may overlap).
                var end = frames;
                for (var next = b + 1; next < blocks; next++)
                {
                    var resume = XenonEdb.U16(data, blockAt[next] + 8 + (track * 6) + 4);
                    if (resume != 0xFFFF)
                    {
                        end = Math.Min(frames, resume + 1);
                        break;
                    }
                }

                var frame = b == 0 ? 0 : start + 1;
                ReadCurve(data, words + (XenonEdb.U16(data, entry) * 2), floats + (XenonEdb.U16(data, entry + 2) * 4), frame, end, frames, curves[track]);
            }
        }

        var rotations = new Quat[bones][];
        for (var bone = 0; bone < bones; bone++)
        {
            var samples = rotations[bone] = new Quat[frames];
            float[] x = curves[bone * 3], y = curves[(bone * 3) + 1], z = curves[(bone * 3) + 2];
            for (var f = 0; f < frames; f++)
            {
                var squared = (x[f] * x[f]) + (y[f] * y[f]) + (z[f] * z[f]);
                samples[f] = squared >= 1f
                    ? Normalize(x[f], y[f], z[f], 0f)
                    : new Quat(x[f], y[f], z[f], MathF.Sqrt(1f - squared));
            }
        }

        var translations = new Vec3[translated.Length][];
        for (var t = 0; t < translated.Length; t++)
        {
            var samples = translations[t] = new Vec3[frames];
            var at = 3 * (bones + t);
            for (var f = 0; f < frames; f++)
            {
                samples[f] = new Vec3(curves[at][f], curves[at + 1][f], curves[at + 2][f]);
            }
        }

        return new XenonClipData(info, hashes, translated, rotations, translations);
    }

    /// <summary>
    /// A clip whose tracks follow <paramref name="boneCount"/> target bones. <paramref name="target"/> maps a
    /// clip bone hash to a target bone (or -1 to drop it); bones the clip lacks keep their bind pose.
    /// </summary>
    public static AnimationClip ToClip(string name, XenonClipData data, int boneCount, Func<uint, int> target)
    {
        var frames = data.Rotations.Length == 0 ? 0 : data.Rotations[0].Length;
        var translation = new Dictionary<int, Vec3[]>();
        for (var i = 0; i < data.TranslatedBones.Length; i++)
        {
            translation[data.TranslatedBones[i]] = data.Translations[i];
        }

        var tracks = new List<AnimationTrack>();
        var taken = new HashSet<int>();
        for (var bone = 0; bone < data.Rotations.Length; bone++)
        {
            var index = target(data.BoneHashes[bone]);
            if (index < 0 || index >= boneCount || !taken.Add(index))
            {
                continue;
            }

            var rotations = data.Rotations[bone];
            var moves = translation.GetValueOrDefault(bone);
            var samples = new AnimationSample[frames];
            for (var f = 0; f < frames; f++)
            {
                samples[f] = new AnimationSample(moves?[f], rotations[f]);
            }

            tracks.Add(new AnimationTrack(index, $"bone {data.BoneHashes[bone]:x8}", samples));
        }

        tracks.Sort((a, b) => a.Bone.CompareTo(b.Bone));
        var fps = data.Info.FramesPerSecond;
        return new AnimationClip(name, frames, fps > 0 ? fps : 30f, fps == 0, true, tracks, data.Info.SkinReference);
    }

    private static void ReadCurve(ReadOnlySpan<byte> data, int words, int floats, int frame, int end, int frames, float[] curve)
    {
        Span<float> coefficients = stackalloc float[8];
        while (frame < end)
        {
            if (words < 0 || words + 2 > data.Length)
            {
                throw new InvalidDataException("Animation descriptor words leave the resource.");
            }

            var word = XenonEdb.U16(data, words);
            words += 2;
            var length = (word >> 8) + 1;
            var mask = word & 0xFF;
            if (mask == 0)
            {
                CheckFloats(data, floats, length);
                for (var i = 0; i < length && frame + i < frames; i++)
                {
                    curve[frame + i] = XenonEdb.F32(data, floats + (i * 4));
                }

                floats += length * 4;
            }
            else
            {
                coefficients.Clear();
                var highest = 0;
                for (var bit = 0; bit < 8; bit++)
                {
                    if ((mask >> bit & 1) != 0)
                    {
                        CheckFloats(data, floats, 1);
                        coefficients[bit] = XenonEdb.F32(data, floats);
                        floats += 4;
                        highest = bit;
                    }
                }

                for (var i = 0; i < length && frame + i < frames; i++)
                {
                    var t = (frame + i) / (float)frames;
                    var value = 0f;
                    for (var k = highest; k >= 0; k--)
                    {
                        value = (value * t) + coefficients[k];
                    }

                    curve[frame + i] = value;
                }
            }

            frame += length;
        }
    }

    private static void CheckFloats(ReadOnlySpan<byte> data, int at, int count)
    {
        if (at < 0 || at + (count * 4L) > data.Length)
        {
            throw new InvalidDataException("Animation samples leave the resource.");
        }
    }

    private static Quat Normalize(float x, float y, float z, float w)
    {
        var length = MathF.Sqrt((x * x) + (y * y) + (z * z) + (w * w));
        return length > 0 ? new Quat(x / length, y / length, z / length, w / length) : Quat.Identity;
    }
}
