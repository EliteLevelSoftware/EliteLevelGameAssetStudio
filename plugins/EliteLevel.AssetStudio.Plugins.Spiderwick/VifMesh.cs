using System.Buffers.Binary;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>One VIF UNPACK: where its data sits and how it is laid out.</summary>
internal readonly record struct VifUnpack(int DataOffset, int Count, int Address, int Components, int ComponentBytes, bool Unsigned, int Cycle);

/// <summary>One GS batch: the UNPACKs between a GIF tag and the MSCNT/MSCAL that runs it.</summary>
internal sealed class VifBatch
{
    public int Offset { get; init; }
    public int Vertices { get; init; }
    public List<VifUnpack> Unpacks { get; } = [];
}

/// <summary>Decoded strip geometry from one batch, in the source's units.</summary>
internal sealed record StripBatch(Vec3[] Positions, Vec3[]? Normals, Vec2[]? Uvs, Vec4[]? Colors, bool[] Kick);

/// <summary>
/// Reads the VIF1 DMA chains the game sends to VU1. Each batch starts with a GIF tag
/// (UNPACK V4-32, one qword, to address 0); the tag's NLOOP is the vertex count.
/// The layouts seen on the disc (address, format):
/// <list type="bullet">
/// <item>worlds: 1 V3-32 position, 1 S8 kick flag, 2 V2-32 UV, 3 V4-8 colour</item>
/// <item>props: 1 V3-16 position (quantised to the mesh bounds), 1 S8 kick, 2 V2-32 UV, 3 V3-32 or V3-8 normal</item>
/// <item>untextured: 1 V3-32 position, 1 S8 kick, 2 V3-32 normal (cycle 2)</item>
/// </list>
/// A set bit 7 in the kick byte means "do not draw a triangle at this vertex" (a strip restart).
/// </summary>
internal static class VifMesh
{
    public static List<VifBatch> ReadBatches(ReadOnlySpan<byte> data, int start, int end) => ReadBatches(data, start, end, out _);

    /// <param name="stop">Where reading stopped: the end, or the first word that is not a VIF code this reader knows.</param>
    public static List<VifBatch> ReadBatches(ReadOnlySpan<byte> data, int start, int end, out int stop)
    {
        var batches = new List<VifBatch>();
        VifBatch? current = null;
        var cycle = 1;
        var offset = start;
        end = Math.Min(end, data.Length);
        while (offset + 4 <= end)
        {
            var code = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            var imm = (int)(code & 0xFFFF);
            var num = (int)((code >> 16) & 0xFF);
            var cmd = (int)((code >> 24) & 0x7F);
            if ((cmd & 0x60) == 0x60)
            {
                var vn = (cmd >> 2) & 3;
                var vl = cmd & 3;
                var count = num == 0 ? 256 : num;
                var components = vn + 1;
                var componentBytes = vl switch { 0 => 4, 1 => 2, 2 => 1, _ => 2 };
                var bytes = vl == 3 ? 2 * count : components * componentBytes * count;
                bytes = (bytes + 3) & ~3;
                var payload = offset + 4;
                if (payload + bytes > end)
                {
                    break;
                }

                var address = imm & 0x3FF;
                var unsigned = (imm & 0x4000) != 0;
                if (vn == 3 && vl == 0 && count == 1 && address == 0)
                {
                    var nloop = BinaryPrimitives.ReadUInt16LittleEndian(data[payload..]) & 0x7FFF;
                    current = new VifBatch { Offset = offset, Vertices = nloop };
                    batches.Add(current);
                }
                else if (current is not null && vl != 3)
                {
                    current.Unpacks.Add(new VifUnpack(payload, count, address, components, componentBytes, unsigned, cycle));
                }

                offset = payload + bytes;
                continue;
            }

            switch (cmd)
            {
                case 0x00 or 0x02 or 0x03 or 0x04 or 0x05 or 0x06 or 0x07 or 0x10 or 0x11 or 0x13:
                    offset += 4;
                    break;
                case 0x01:
                    cycle = imm & 0xFF;
                    offset += 4;
                    break;
                case 0x14 or 0x15 or 0x17:
                    current = null;
                    offset += 4;
                    break;
                case 0x20:
                    offset += 8;
                    break;
                case 0x30 or 0x31:
                    offset += 20;
                    break;
                case 0x4A:
                    offset += 4 + ((num == 0 ? 256 : num) * 8);
                    break;
                case 0x50 or 0x51:
                    offset += 4 + ((imm == 0 ? 65536 : imm) * 16);
                    break;
                default:
                    stop = offset;
                    return batches;
            }
        }

        stop = offset;
        return batches;
    }

    /// <param name="boundsMin">Mesh bounds, used to expand V3-16 positions.</param>
    public static StripBatch? Decode(ReadOnlySpan<byte> data, VifBatch batch, Vec3 boundsMin, Vec3 boundsMax)
    {
        VifUnpack? position = null;
        VifUnpack? kick = null;
        VifUnpack? uv = null;
        VifUnpack? stq = null;
        VifUnpack? colour = null;
        VifUnpack? normal = null;
        foreach (var unpack in batch.Unpacks)
        {
            switch (unpack.Address, unpack.Components, unpack.ComponentBytes)
            {
                case (1, 3, 4) or (1, 3, 2) when position is null:
                    position = unpack;
                    break;
                case (1, 1, 1):
                    kick ??= unpack;
                    break;
                case (2, 2, 4):
                    uv ??= unpack;
                    break;
                case (2, 4, 4):
                    stq ??= unpack;
                    break;
                case (2, 3, 4) when unpack.Cycle == 2:
                    normal ??= unpack;
                    break;
                case (3, 4, 1):
                    colour ??= unpack;
                    break;
                case (3, 3, 4) or (3, 3, 1):
                    normal ??= unpack;
                    break;
                case (3, 4, 4):
                    colour ??= unpack;
                    break;
                default:
                    if (unpack.Address == 1 && position is not null)
                    {
                        // A second run to the same address is a layout this reader does not know.
                        return null;
                    }

                    break;
            }
        }

        if (position is not { } pos || pos.Count < 3)
        {
            return null;
        }

        var n = pos.Count;
        var positions = new Vec3[n];
        for (var i = 0; i < n; i++)
        {
            if (pos.ComponentBytes == 4)
            {
                var p = pos.DataOffset + (i * 12);
                positions[i] = new Vec3(Float(data, p), Float(data, p + 4), Float(data, p + 8));
            }
            else
            {
                var p = pos.DataOffset + (i * 6);
                positions[i] = new Vec3(
                    Expand(BinaryPrimitives.ReadUInt16LittleEndian(data[p..]), boundsMin.X, boundsMax.X),
                    Expand(BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 2)..]), boundsMin.Y, boundsMax.Y),
                    Expand(BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 4)..]), boundsMin.Z, boundsMax.Z));
            }
        }

        foreach (var p in positions)
        {
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)
                || Math.Abs(p.X) > 1e6f || Math.Abs(p.Y) > 1e6f || Math.Abs(p.Z) > 1e6f)
            {
                return null;
            }
        }

        var kicks = new bool[n];
        if (kick is { } k)
        {
            for (var i = 0; i < Math.Min(n, k.Count); i++)
            {
                kicks[i] = (data[k.DataOffset + i] & 0x80) != 0;
            }
        }
        else
        {
            kicks[0] = kicks[1] = true;
        }

        Vec2[]? uvs = null;
        if (uv is { } u && u.Count >= n)
        {
            uvs = new Vec2[n];
            for (var i = 0; i < n; i++)
            {
                var p = u.DataOffset + (i * 8);
                uvs[i] = new Vec2(Float(data, p), Float(data, p + 4));
            }
        }
        else if (stq is { } s && s.Count >= n)
        {
            uvs = new Vec2[n];
            for (var i = 0; i < n; i++)
            {
                var p = s.DataOffset + (i * 16);
                var q = Float(data, p + 8);
                q = Math.Abs(q) < 1e-6f ? 1f : q;
                uvs[i] = new Vec2(Float(data, p) / q, Float(data, p + 4) / q);
            }
        }

        Vec4[]? colours = null;
        if (colour is { } c && c.Count >= n)
        {
            colours = new Vec4[n];
            for (var i = 0; i < n; i++)
            {
                if (c.ComponentBytes == 1)
                {
                    var p = c.DataOffset + (i * 4);
                    colours[i] = new Vec4(Channel(data[p]), Channel(data[p + 1]), Channel(data[p + 2]), Channel(data[p + 3]));
                }
                else
                {
                    var p = c.DataOffset + (i * 16);
                    colours[i] = new Vec4(Channel(Float(data, p)), Channel(Float(data, p + 4)), Channel(Float(data, p + 8)), Channel(Float(data, p + 12)));
                }
            }
        }

        Vec3[]? normals = null;
        if (normal is { } nm && nm.Count >= n)
        {
            normals = new Vec3[n];
            for (var i = 0; i < n; i++)
            {
                if (nm.ComponentBytes == 4)
                {
                    var p = nm.DataOffset + (i * 12);
                    normals[i] = new Vec3(Float(data, p), Float(data, p + 4), Float(data, p + 8));
                }
                else
                {
                    var p = nm.DataOffset + (i * 3);
                    normals[i] = new Vec3((sbyte)data[p] / 127f, (sbyte)data[p + 1] / 127f, (sbyte)data[p + 2] / 127f);
                }
            }
        }

        return new StripBatch(positions, normals, uvs, colours, kicks);
    }

    /// <summary>Strip triangles, alternating winding, skipping vertices with the kick bit set.</summary>
    public static IEnumerable<(int A, int B, int C)> StripTriangles(bool[] kick)
    {
        for (var i = 2; i < kick.Length; i++)
        {
            if (kick[i])
            {
                continue;
            }

            yield return (i & 1) == 0 ? (i - 2, i - 1, i) : (i - 1, i - 2, i);
        }
    }

    private static float Float(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);

    private static float Expand(ushort value, float min, float max) => min + (value / 65535f * (max - min));

    /// <summary>PS2 colour channels treat 0x80 as full intensity.</summary>
    private static float Channel(float value) => Math.Clamp(value / 128f, 0f, 1f);
}
