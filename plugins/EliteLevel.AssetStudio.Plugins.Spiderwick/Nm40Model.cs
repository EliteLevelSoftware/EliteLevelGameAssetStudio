using System.Buffers.Binary;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>A decoded character mesh: geometry plus each vertex's skin in hier bone numbers.</summary>
internal sealed record Nm40Mesh(
    MeshVertex[] Vertices,
    MeshSurface[] Surfaces,
    int[] SurfaceSlots,
    VertexSkin[] Skin,
    int HighestBone,
    int Chains,
    int Batches,
    int Triangles);

/// <summary>
/// NM40, a skinned character mesh (versions 1 and 2). Fields this reader uses:
/// <list type="bullet">
/// <item>0x04 version; 0x08 skin matrix count (u16)</item>
/// <item>0x40 position offset, 0x50 position scale (3 floats each)</item>
/// <item>0x5C mesh-table entry count, 0x60 its offset in qwords; each entry is
/// (u16, u16, u32 texture slot, u32 part count, u32 part record offset)</item>
/// <item>0x6C offset in qwords of the skin bitmask: bit i set means hier bone i is
/// skinned, and skin matrix k is the k-th set bit</item>
/// </list>
/// The geometry is a set of VIF chains, each starting with STCYCL 4/4, BASE, OFFSET and ITOP.
/// A skinned batch is one UNPACK V4-16 to address 0 (a header qword, then the vertices) and one
/// UNPACK V4-16 to address 127 (the strip index list). The header's word 3 counts the
/// four-qword vertices (low byte plus high byte), which come first; the rest have three qwords.
/// <list type="bullet">
/// <item>four qwords: (x, y, z, slot) (u, v, w0, w1) (n, n, n, w2) (b0, b1, b2, b3)</item>
/// <item>three qwords: (x, y, z, bA) (u, v, wA, slot) (n, n, n, bB)</item>
/// </list>
/// U and V are in 1/4096 of the texture (the GS ST range), so 4096 is the far edge.
/// Bone words are skin matrix addresses (index × 4; −4 is none), weights are in 1/4096 and the
/// last weight is what is left of 4096. Each index is a slot number (low 14 bits) in a vertex
/// cache that lasts for the whole chain; bit 15 means "no triangle here" (a strip restart).
/// Batches that upload anything else (the outline chain, the UV-only redraw passes, the
/// one-qword batch that ends some chains) are not geometry this reader draws.
/// </summary>
internal static class Nm40Model
{
    public const int Magic = 0x3034_4D4E;
    private const ushort NoBone = 0xFFFC;

    public static bool IsMesh(ReadOnlySpan<byte> data) =>
        data.Length >= 0x80 && BinaryPrimitives.ReadInt32LittleEndian(data) == Magic;

    /// <summary>Hier bone numbers in skin-matrix order, from the skin bitmask.</summary>
    public static int[] SkinBones(ReadOnlySpan<byte> data)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        var offset = BinaryPrimitives.ReadInt32LittleEndian(data[0x6C..]) * 16;
        var bones = new List<int>(count);
        if (offset <= 0 || offset >= data.Length)
        {
            return [];
        }

        for (var bit = 0; bones.Count < count && offset + (bit >> 3) < data.Length; bit++)
        {
            if ((data[offset + (bit >> 3)] & (1 << (bit & 7))) != 0)
            {
                bones.Add(bit);
            }
        }

        return bones.ToArray();
    }

    /// <summary>The texture slot each part (in chain order) draws with.</summary>
    public static int[] PartSlots(ReadOnlySpan<byte> data)
    {
        var count = BinaryPrimitives.ReadInt32LittleEndian(data[0x5C..]);
        var table = BinaryPrimitives.ReadInt32LittleEndian(data[0x60..]) * 16;
        var slots = new List<int>();
        if (count is <= 0 or > 64 || table <= 0 || table + (count * 16) > data.Length)
        {
            return [];
        }

        for (var i = 0; i < count; i++)
        {
            var entry = data[(table + (i * 16))..];
            var slot = BinaryPrimitives.ReadInt32LittleEndian(entry[4..]);
            var parts = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
            for (var p = 0; p < parts && p < 64; p++)
            {
                slots.Add(Math.Clamp(slot, 0, 7));
            }
        }

        return slots.ToArray();
    }

    public static Nm40Mesh Read(ReadOnlySpan<byte> data)
    {
        if (!IsMesh(data))
        {
            throw new InvalidDataException("Not an NM40 character mesh.");
        }

        var offset = new Vec3(F(data, 0x40), F(data, 0x44), F(data, 0x48));
        var scale = new Vec3(F(data, 0x50), F(data, 0x54), F(data, 0x58));
        var skinBones = SkinBones(data);
        var partSlots = PartSlots(data);
        var vertices = new List<MeshVertex>();
        var skin = new List<VertexSkin>();
        var surfaces = new List<MeshSurface>();
        var surfaceSlots = new List<int>();
        var highest = -1;
        var batchCount = 0;
        var triangleCount = 0;
        var starts = ChainStarts(data);
        var chain = 0;
        Span<int> bones = stackalloc int[4];
        Span<int> weights = stackalloc int[4];
        for (var c = 0; c < starts.Count; c++)
        {
            var end = c + 1 < starts.Count ? starts[c + 1] : data.Length;
            var batches = ReadBatches(data, starts[c], end).Where(batch => batch.Skinned).ToList();
            if (batches.Count == 0)
            {
                continue;
            }

            var slot = chain < partSlots.Length ? partSlots[chain] : 0;
            var cache = new Dictionary<int, int>();
            var indices = new List<int>();
            foreach (var batch in batches)
            {
                var q = data.Slice(batch.Data, batch.Qwords * 8);
                var four = (Word(q, 0, 3) & 0xFF) + ((Word(q, 0, 3) >> 8) & 0xFF);
                var count = Word(q, 0, 1);
                var row = 1;
                for (var v = 0; v < count; v++)
                {
                    var wide = v < four;
                    if (row + (wide ? 4 : 3) > batch.Qwords)
                    {
                        break;
                    }

                    bones.Fill(-1);
                    weights.Clear();
                    int slotId;
                    if (wide)
                    {
                        slotId = Word(q, row, 3);
                        weights[0] = Word(q, row + 1, 2);
                        weights[1] = Word(q, row + 1, 3);
                        weights[2] = Word(q, row + 2, 3);
                        for (var k = 0; k < 4; k++)
                        {
                            bones[k] = Bone(Word(q, row + 3, k));
                        }

                        weights[3] = bones[3] >= 0 ? 4096 - weights[0] - weights[1] - weights[2] : 0;
                    }
                    else
                    {
                        slotId = Word(q, row + 1, 3);
                        bones[0] = Bone(Word(q, row, 3));
                        bones[1] = Bone(Word(q, row + 2, 3));
                        weights[0] = bones[1] >= 0 ? Word(q, row + 1, 2) : 4096;
                        weights[1] = bones[1] >= 0 ? 4096 - weights[0] : 0;
                    }

                    var position = new Vec3(
                        offset.X + (Word(q, row, 0) * scale.X),
                        offset.Y + (Word(q, row, 1) * scale.Y),
                        offset.Z + (Word(q, row, 2) * scale.Z));
                    var uv = new Vec2(Word(q, row + 1, 0) / 4096f, Word(q, row + 1, 1) / 4096f);
                    cache[slotId & 0x3FFF] = vertices.Count;
                    vertices.Add(new MeshVertex(position, new Vec3(0, 0, 1), uv, new Vec4(1, 1, 1, 1)));
                    skin.Add(Skin(bones, weights, skinBones, ref highest));
                    row += wide ? 4 : 3;
                }

                var indexCount = Word(q, 0, 0) & 0x7FFF;
                var list = data.Slice(batch.Indices, batch.IndexQwords * 8);
                var ring = new int[3];
                var filled = 0;
                for (var k = 0; k < indexCount && (k * 2) + 2 <= list.Length; k++)
                {
                    var raw = BinaryPrimitives.ReadUInt16LittleEndian(list[(k * 2)..]);
                    var vertex = cache.TryGetValue(raw & 0x3FFF, out var found) ? found : -1;
                    ring[0] = ring[1];
                    ring[1] = ring[2];
                    ring[2] = vertex;
                    filled++;
                    if (filled < 3 || (raw & 0x8000) != 0 || ring[0] < 0 || ring[1] < 0 || ring[2] < 0)
                    {
                        continue;
                    }

                    var (a, b) = k % 2 == 0 ? (ring[0], ring[1]) : (ring[1], ring[0]);
                    if (a == b || b == ring[2] || a == ring[2])
                    {
                        continue;
                    }

                    indices.Add(a);
                    indices.Add(b);
                    indices.Add(ring[2]);
                    triangleCount++;
                }

                batchCount++;
            }

            if (indices.Count > 0)
            {
                surfaces.Add(new MeshSurface($"part {chain}", indices.ToArray(), slot, false));
                surfaceSlots.Add(slot);
            }

            chain++;
        }

        if (surfaces.Count == 0)
        {
            throw new InvalidDataException("No skinned VIF chain in this character mesh decoded.");
        }

        var withNormals = FaceNormals(vertices, surfaces);
        return new Nm40Mesh(withNormals, surfaces.ToArray(), surfaceSlots.ToArray(), skin.ToArray(), highest, chain, batchCount, triangleCount);
    }

    private static VertexSkin Skin(Span<int> bones, Span<int> weights, int[] skinBones, ref int highest)
    {
        Span<(int Joint, float Weight)> items = stackalloc (int, float)[4];
        var n = 0;
        for (var k = 0; k < 4; k++)
        {
            if (bones[k] < 0 || weights[k] <= 0)
            {
                continue;
            }

            var joint = bones[k] < skinBones.Length ? skinBones[bones[k]] : bones[k];
            highest = Math.Max(highest, joint);
            items[n++] = (joint, weights[k] / 4096f);
        }

        if (n == 0)
        {
            return new VertexSkin(0, 0, 0, 0, 1, 0, 0, 0);
        }

        var used = items[..n];
        used.Sort((x, y) => y.Weight.CompareTo(x.Weight));
        (int Joint, float Weight) At(Span<(int Joint, float Weight)> list, int i) => i < list.Length ? list[i] : (0, 0f);
        return new VertexSkin(
            At(used, 0).Joint, At(used, 1).Joint, At(used, 2).Joint, At(used, 3).Joint,
            At(used, 0).Weight, At(used, 1).Weight, At(used, 2).Weight, At(used, 3).Weight);
    }

    private static int Bone(int word) => word < 0 ? -1 : word / 4;

    private static int Word(ReadOnlySpan<byte> q, int row, int column) =>
        BinaryPrimitives.ReadInt16LittleEndian(q[((row * 8) + (column * 2))..]);

    private static float F(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);

    /// <summary>Offsets of STCYCL 4/4 followed by BASE, OFFSET and ITOP.</summary>
    internal static List<int> ChainStarts(ReadOnlySpan<byte> data)
    {
        var starts = new List<int>();
        for (var offset = 0x80; offset + 16 <= data.Length; offset += 4)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]) == 0x0100_0404
                && data[offset + 7] == 0x03 && data[offset + 11] == 0x02 && data[offset + 15] == 0x04)
            {
                starts.Add(offset);
            }
        }

        return starts;
    }

    private sealed class Batch
    {
        public int Data;
        public int Qwords;
        public int Indices;
        public int IndexQwords;
        public bool Skinned;
    }

    /// <summary>Batches in one chain. A batch is skinned when it is V4-16 data plus a V4-16 index list and nothing else.</summary>
    private static List<Batch> ReadBatches(ReadOnlySpan<byte> data, int start, int end)
    {
        var batches = new List<Batch>();
        Batch? current = null;
        var offset = start;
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
                var bytes = vl == 3 ? 2 * count : (vn + 1) * (vl switch { 0 => 4, 1 => 2, _ => 1 }) * count;
                bytes = (bytes + 3) & ~3;
                var payload = offset + 4;
                if (payload + bytes > end)
                {
                    break;
                }

                var address = imm & 0x3FF;
                var v4s16 = vn == 3 && vl == 1;
                if (address == 0)
                {
                    current = new Batch { Data = payload, Qwords = count, Skinned = v4s16 };
                    batches.Add(current);
                }
                else if (current is not null)
                {
                    if (v4s16 && address == 127 && current.IndexQwords == 0)
                    {
                        current.Indices = payload;
                        current.IndexQwords = count;
                    }
                    else
                    {
                        current.Skinned = false;
                    }
                }

                offset = payload + bytes;
                continue;
            }

            switch (cmd)
            {
                case 0x00 or 0x01 or 0x02 or 0x03 or 0x04 or 0x05 or 0x06 or 0x07 or 0x10 or 0x11 or 0x13:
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
                    offset = end;
                    break;
            }
        }

        foreach (var batch in batches)
        {
            if (batch.IndexQwords == 0 || batch.Qwords < 2)
            {
                batch.Skinned = false;
            }
        }

        return batches;
    }

    private static MeshVertex[] FaceNormals(List<MeshVertex> vertices, List<MeshSurface> surfaces)
    {
        var sums = new Vec3[vertices.Count];
        foreach (var surface in surfaces)
        {
            for (var i = 0; i + 2 < surface.Indices.Length; i += 3)
            {
                var a = vertices[surface.Indices[i]].Position;
                var b = vertices[surface.Indices[i + 1]].Position;
                var c = vertices[surface.Indices[i + 2]].Position;
                var ux = b.X - a.X;
                var uy = b.Y - a.Y;
                var uz = b.Z - a.Z;
                var vx = c.X - a.X;
                var vy = c.Y - a.Y;
                var vz = c.Z - a.Z;
                var n = new Vec3((uy * vz) - (uz * vy), (uz * vx) - (ux * vz), (ux * vy) - (uy * vx));
                foreach (var index in (int[])[surface.Indices[i], surface.Indices[i + 1], surface.Indices[i + 2]])
                {
                    var s = sums[index];
                    sums[index] = new Vec3(s.X + n.X, s.Y + n.Y, s.Z + n.Z);
                }
            }
        }

        var output = new MeshVertex[vertices.Count];
        for (var i = 0; i < output.Length; i++)
        {
            var s = sums[i];
            var length = MathF.Sqrt((s.X * s.X) + (s.Y * s.Y) + (s.Z * s.Z));
            var normal = length < 1e-12f ? new Vec3(0, 0, 1) : new Vec3(s.X / length, s.Y / length, s.Z / length);
            output[i] = vertices[i] with { Normal = normal };
        }

        return output;
    }
}
