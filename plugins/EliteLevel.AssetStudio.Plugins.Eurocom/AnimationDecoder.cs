using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

public sealed class DecodedAnimation
{
    public required uint Hash { get; init; }
    public required int Frames { get; init; }
    public required int Bones { get; init; }
    public required int Chunks { get; init; }
    public required int SeekEntriesChecked { get; init; }
    public required Quat[][] Rotations { get; init; }
    public required Vec3?[][] Translations { get; init; }
    public required uint SkinReference { get; init; }
}

public static class AnimationDecoder
{
    public readonly record struct Entry(int Index, uint Hash, int Address, int MotionOffset, int MotionSize, uint SkinReference, int Frames, int Bones);

    public static IReadOnlyList<Entry> Entries(ReadOnlySpan<byte> data)
    {
        var bin = new Bin(data);
        var list = ReadHashArray(bin, 0x58);
        var entries = new List<Entry>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            var at = list.Data + 32 * i;
            var address = (int)bin.U32(at + 8);
            if (address <= 0 || address + 0x98 > data.Length)
            {
                throw new InvalidDataException($"Animation {i} header at 0x{address:X} is outside the file.");
            }

            var bones = bin.U8(address + 0x14);
            entries.Add(new Entry(
                i,
                bin.U32(at),
                address,
                (int)bin.U32(at + 16),
                (int)bin.U32(at + 24),
                bin.U32(at + 28),
                bin.U16(address + 0x0E),
                bones));
        }

        return entries;
    }

    public static DecodedAnimation Decode(ReadOnlySpan<byte> data, Entry entry)
    {
        var bin = new Bin(data);
        if (entry.Bones == 0 || entry.Frames <= 0)
        {
            return Empty(entry, 0);
        }

        var maskAt = entry.Address + 0x60;
        var root = new Vec3(bin.F32(entry.Address + 0x8C), bin.F32(entry.Address + 0x90), bin.F32(entry.Address + 0x94));
        var (stride, ends) = ChunkTable(bin, entry);
        var rotations = new Quat[entry.Frames][];
        var translations = new Vec3?[entry.Frames][];
        var start = 0;
        var seekChecked = 0;
        for (var chunk = 0; chunk < ends.Count; chunk++)
        {
            var endFrame = ends[chunk];
            var position = entry.MotionOffset + chunk * stride;
            var span = endFrame - start + 1 + (chunk < ends.Count - 1 ? 1 : 0);
            if (position < 0 || position + 2 > entry.MotionOffset + entry.MotionSize || position + 2 > data.Length)
            {
                throw new InvalidDataException($"Animation chunk {chunk} is outside its motion data.");
            }

            var headerDwords = bin.U16(position);
            var descriptor = position + 2;
            var pool = position + headerDwords * 4;
            var seekCount = (span - 1) >> 7;
            var channels = new List<(int End, float[] Coefficients)>[entry.Bones][];
            var cursor = descriptor;
            for (var bone = 0; bone < entry.Bones; bone++)
            {
                var channelCount = HasTranslation(data, maskAt, bone) ? 6 : 3;
                channels[bone] = new List<(int End, float[] Coefficients)>[channelCount];
                for (var channel = 0; channel < channelCount; channel++)
                {
                    var floatCount = bin.U16(cursor);
                    var descriptorUnits = bin.U16(cursor + 2);
                    var seeks = new (int Floats, int Frame, int Word)[seekCount];
                    for (var seek = 0; seek < seekCount; seek++)
                    {
                        var at = cursor + 4 + 6 * seek;
                        seeks[seek] = (bin.U16(at), bin.U16(at + 2), bin.U16(at + 4));
                    }

                    var word = cursor + 4 + 6 * seekCount;
                    var wordEnd = cursor + 2 * descriptorUnits;
                    var floatCursor = pool;
                    var frameEnd = start;
                    var consumed = 0;
                    var segments = new List<(int End, float[] Coefficients)>();
                    while (word < wordEnd)
                    {
                        var packed = bin.U16(word);
                        var length = packed >> 6;
                        var coefficientMask = packed & 63;
                        foreach (var seek in seeks)
                        {
                            if (cursor + 2 * seek.Word != word)
                            {
                                continue;
                            }

                            if (seek.Floats != consumed || seek.Frame != frameEnd)
                            {
                                throw new InvalidDataException($"Seek table mismatch in chunk {chunk}, bone {bone}, channel {channel}.");
                            }

                            seekChecked++;
                        }

                        var coefficients = new float[6];
                        var taken = 0;
                        for (var bit = 0; bit < 6; bit++)
                        {
                            if (((coefficientMask >> bit) & 1) == 0)
                            {
                                continue;
                            }

                            coefficients[bit] = bin.F32(floatCursor + 4 * taken);
                            taken++;
                        }

                        frameEnd += length;
                        segments.Add((frameEnd, coefficients));
                        floatCursor += 4 * taken;
                        consumed += taken;
                        word += 2;
                    }

                    if (consumed != floatCount)
                    {
                        throw new InvalidDataException($"Float count mismatch in chunk {chunk}, bone {bone}, channel {channel}: {consumed} vs {floatCount}.");
                    }

                    if (segments.Count == 0 || segments[^1].End < endFrame)
                    {
                        throw new InvalidDataException($"Animation segments end before chunk {chunk}.");
                    }

                    channels[bone][channel] = segments;
                    pool += 4 * floatCount;
                    cursor += descriptorUnits * 2;
                }
            }

            var described = cursor - position;
            var padded = headerDwords * 4;
            if (described < 0 || padded - described is < 0 or >= 4)
            {
                throw new InvalidDataException("Animation descriptors are not padded to 4 bytes.");
            }

            for (var frame = start; frame <= endFrame; frame++)
            {
                var time = frame / (float)entry.Frames;
                var rotation = new Quat[entry.Bones];
                var translation = new Vec3?[entry.Bones];
                for (var bone = 0; bone < entry.Bones; bone++)
                {
                    var values = new float[channels[bone].Length];
                    for (var channel = 0; channel < values.Length; channel++)
                    {
                        var coefficients = channels[bone][channel][^1].Coefficients;
                        foreach (var segment in channels[bone][channel])
                        {
                            if (frame <= segment.End)
                            {
                                coefficients = segment.Coefficients;
                                break;
                            }
                        }

                        values[channel] = Polynomial.Evaluate(coefficients, time);
                    }

                    Vec3? local = null;
                    float x;
                    float y;
                    float z;
                    if (values.Length == 6)
                    {
                        local = new Vec3(values[0], values[1], values[2]);
                        x = values[3];
                        y = values[4];
                        z = values[5];
                    }
                    else
                    {
                        x = values[0];
                        y = values[1];
                        z = values[2];
                    }

                    var negative = false;
                    if (z >= 2f)
                    {
                        z -= 4f;
                        negative = true;
                    }

                    rotation[bone] = Quaternions.FromXyz(x, y, z, negative);
                    if (bone == 0 && local is Vec3 rootTranslation)
                    {
                        local = new Vec3(rootTranslation.X + root.X, rootTranslation.Y + root.Y, rootTranslation.Z + root.Z);
                    }

                    translation[bone] = local;
                }

                if (frame >= 0 && frame < entry.Frames)
                {
                    rotations[frame] = rotation;
                    translations[frame] = translation;
                }
            }

            start = endFrame + 1;
        }

        return new DecodedAnimation
        {
            Hash = entry.Hash,
            Frames = entry.Frames,
            Bones = entry.Bones,
            Chunks = ends.Count,
            SeekEntriesChecked = seekChecked,
            Rotations = rotations,
            Translations = translations,
            SkinReference = entry.SkinReference
        };
    }

    private static DecodedAnimation Empty(Entry entry, int chunks) => new()
    {
        Hash = entry.Hash,
        Frames = entry.Frames,
        Bones = entry.Bones,
        Chunks = chunks,
        SeekEntriesChecked = 0,
        Rotations = [],
        Translations = [],
        SkinReference = entry.SkinReference
    };

    private static bool HasTranslation(ReadOnlySpan<byte> data, int offset, int bone)
    {
        if (bone < 0 || bone >= 128)
        {
            return false;
        }

        return (data[offset + (bone >> 3)] & (1 << (bone & 7))) != 0;
    }

    private static (int Stride, List<int> Ends) ChunkTable(Bin bin, Entry entry)
    {
        var field = OptionalField(bin, entry.Address + 0x38, 5);
        if (field is null)
        {
            return (entry.MotionSize, [entry.Frames - 1]);
        }

        var low = bin.U16(field.Value);
        var high = bin.U16(field.Value + 2);
        var stride = ((high * 65536 + low) + 31) & ~31;
        var ends = new List<int>();
        while (true)
        {
            var end = bin.U16(field.Value + 4 + 2 * ends.Count);
            ends.Add(end);
            if (end >= entry.Frames - 1)
            {
                break;
            }

            if (ends.Count > 10_000)
            {
                throw new InvalidDataException("Animation chunk table does not terminate.");
            }
        }

        return (stride, ends);
    }

    private static int? OptionalField(Bin bin, int word, int index)
    {
        var value = bin.I32(word);
        var mask = value & 0xFF;
        if (((mask >> index) & 1) == 0)
        {
            return null;
        }

        var table = word + (value >> 8);
        var setBits = System.Numerics.BitOperations.PopCount((uint)(mask & ((1 << index) - 1)));
        table += 4 * setBits;
        return table + (bin.I32(table) >> 8);
    }

    private readonly record struct HashArray(int Count, int Data);

    private static HashArray ReadHashArray(Bin bin, int field)
    {
        var count = bin.I16(field);
        if (count < 0)
        {
            count = 0;
        }

        return new HashArray(count, field + 4 + bin.I32(field + 4));
    }
}
