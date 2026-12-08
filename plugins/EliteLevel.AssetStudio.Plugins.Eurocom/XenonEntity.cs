using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

/// <summary>A submesh record: triangle list range, vertex range and material hash.</summary>
public sealed record XenonSubmesh(int Triangles, int VertexBase, int FirstVertex, int VertexCount, int FirstIndex, uint Material);

/// <summary>A decoded Xbox 360 entity: bind-pose geometry with one surface per submesh.</summary>
public sealed record XenonMesh(Vec3[] Positions, Vec2[] Uvs, int[] Indices, XenonSubmesh[] Submeshes, int BoneCount, string? Note, XenonEntitySkin? Skin = null);

/// <summary>
/// Skinning in the entity's own bone order: four influences per vertex (<see cref="Joints"/> and
/// <see cref="Weights"/>, four entries per vertex, weights summing to 1) and each entity bone's hash, which
/// names the bone in the skin and in clips.
/// </summary>
/// A one-bone entity has no bone table; <see cref="Candidates"/> then lists hashes that may name its bone
/// (the skin that lists the entity picks the one it has).
public sealed record XenonEntitySkin(uint[] BoneHashes, byte[] Joints, float[] Weights, uint[]? Candidates = null);

/// <summary>
/// Xbox 360 entity (mesh) resources. Header: bone count at 0x7C, vertex count at 0x80, index count at 0x84,
/// bounds at 0xA0/0xB0. Submeshes are 32-byte records (flags 0x00030000 | submesh number, triangle count, part vertex base,
/// first vertex in the part, vertex count, first index, material hash). Indices are big-endian u16 triangle
/// lists relative to the part vertex base. Positions are float3 (stride 12), stored right after the
/// relocation table or right after the indices (the header bounds cover only the first part); half2 UVs sit before the skin streams (8-byte half weights
/// and 4-byte bone indices) or at the very end of static meshes. Packed normals are not read; the viewer
/// rebuilds smooth normals.
/// Skinned entities end with four half-float weights (8 bytes) then four u8 bone indices (4 bytes) per vertex.
/// A mesh with one part indexes its entity bones directly; with several parts (different part vertex bases)
/// each part has a palette right after the part records: a u8 count, then that many u8 entity bone indices,
/// one palette per part in part order. The entity bone table is one 8-byte entry per bone, sorted by hash:
/// u32 hash, three bytes, then the bone index (0, 1, 2, ... in order). One-bone entities have no table.
/// </summary>
public static class XenonEntity
{
    private const int SubmeshRecord = 32;

    public static XenonMesh Read(ReadOnlySpan<byte> resource)
    {
        if (resource.Length < 0x100 || resource[3] != 0x09)
        {
            throw new InvalidDataException("This resource is not an entity.");
        }

        var bones = (int)XenonEdb.U32(resource, 0x7C);
        var vertexCount = (int)XenonEdb.U32(resource, 0x80);
        var indexCount = (int)XenonEdb.U32(resource, 0x84);
        if (vertexCount == 0 && indexCount == 0)
        {
            return new XenonMesh([], [], [], [], bones, "empty entity (a locator with no geometry)");
        }

        if (vertexCount <= 0 || vertexCount > 0x100000 || indexCount <= 0 || indexCount > 0x1000000 || indexCount * 2 > resource.Length)
        {
            throw new InvalidDataException($"Entity counts are not plausible ({vertexCount} vertices, {indexCount} indices).");
        }

        var relocationEnd = XenonEdb.RelocationEnd(resource, out var relocationTable);
        var submeshes = Submeshes(resource, vertexCount, indexCount, Math.Min(relocationTable, 0x400000), out var recordsEnd, out var chainEnd);
        var indexStart = FindIndices(resource, submeshes, indexCount, vertexCount, recordsEnd, relocationTable);
        var afterIndices = (indexStart + (indexCount * 2) + 15) & ~15;
        // Static meshes and most skinned ones keep positions right after the relocation table (28 or 40
        // bytes per vertex follow it). Some skinned meshes keep them before the table, after the indices,
        // and only the 28 bytes of the other streams follow it.
        var perVertexAfter = (resource.Length - relocationEnd) / (double)vertexCount;
        var preferred = bones > 0 && perVertexAfter < 40 ? afterIndices : relocationEnd;
        var other = preferred == relocationEnd ? afterIndices : relocationEnd;
        var positions = -1;
        if (PositionScore(resource, preferred, vertexCount, submeshes, indexStart) < double.MaxValue)
        {
            positions = preferred;
        }
        else if (PositionScore(resource, other, vertexCount, submeshes, indexStart) < double.MaxValue)
        {
            positions = other;
        }

        if (positions < 0)
        {
            throw new InvalidDataException("No vertex position stream fits the mesh.");
        }

        var points = new Vec3[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            var at = positions + (i * 12);
            points[i] = new Vec3(XenonEdb.F32(resource, at), XenonEdb.F32(resource, at + 4), XenonEdb.F32(resource, at + 8));
        }

        string? note = null;
        var uvs = new Vec2[vertexCount];
        var uvStart = resource.Length - (vertexCount * 4) - (bones > 0 ? vertexCount * 12 : 0);
        if (!ReadUvs(resource, uvStart, uvs))
        {
            Array.Clear(uvs);
            note = "UV stream not found";
        }

        var indices = new int[indexCount];
        foreach (var submesh in submeshes)
        {
            for (var i = 0; i < submesh.Triangles * 3; i++)
            {
                var slot = submesh.FirstIndex + i;
                indices[slot] = submesh.VertexBase + XenonEdb.U16(resource, indexStart + (slot * 2));
            }
        }

        XenonEntitySkin? skin = null;
        if (bones > 0)
        {
            try
            {
                skin = ReadSkin(resource, vertexCount, bones, submeshes, chainEnd);
            }
            catch (InvalidDataException ex)
            {
                note = note is null ? "skin weights not read: " + ex.Message : note + "; skin weights not read: " + ex.Message;
            }
        }

        return new XenonMesh(points, uvs, indices, submeshes, bones, note, skin);
    }

    /// <summary>Reads the weights, bone indices, part palettes and entity bone table of a skinned entity.</summary>
    public static XenonEntitySkin ReadSkin(ReadOnlySpan<byte> resource, int vertexCount, int bones, XenonSubmesh[] submeshes, int palettesAt)
    {
        var weightsAt = resource.Length - (vertexCount * 12);
        var indicesAt = resource.Length - (vertexCount * 4);
        if (weightsAt < 0x90 || bones > 0xFF)
        {
            throw new InvalidDataException("the skin streams do not fit");
        }

        uint[]? candidates = null;
        uint[] hashes;
        if (bones == 1)
        {
            candidates = SingleBoneCandidates(resource, weightsAt);
            hashes = [0];
        }
        else
        {
            hashes = BoneTable(resource, bones, weightsAt);
        }

        var parts = submeshes.Select(item => item.VertexBase).Distinct().Order().ToArray();
        byte[][] palettes;
        if (parts.Length <= 1)
        {
            palettes = [Enumerable.Range(0, bones).Select(index => (byte)index).ToArray()];
            parts = [0];
        }
        else
        {
            palettes = new byte[parts.Length][];
            var at = palettesAt;
            for (var p = 0; p < parts.Length; p++)
            {
                if (at >= resource.Length || resource[at] == 0 || resource[at] > bones || at + 1 + resource[at] > resource.Length)
                {
                    throw new InvalidDataException("a part bone palette is missing");
                }

                palettes[p] = resource.Slice(at + 1, resource[at]).ToArray();
                if (palettes[p].Any(index => index >= bones))
                {
                    throw new InvalidDataException("a part bone palette names a bone past the count");
                }

                at += 1 + resource[at];
            }
        }

        var joints = new byte[vertexCount * 4];
        var weights = new float[vertexCount * 4];
        var part = 0;
        for (var v = 0; v < vertexCount; v++)
        {
            while (part + 1 < parts.Length && v >= parts[part + 1])
            {
                part++;
            }

            var palette = palettes[part];
            var total = 0f;
            for (var k = 0; k < 4; k++)
            {
                var weight = (float)BitConverter.UInt16BitsToHalf(XenonEdb.U16(resource, weightsAt + (v * 8) + (k * 2)));
                var local = resource[indicesAt + (v * 4) + k];
                // Unused slots hold tiny or negative leftovers; drop them.
                if (!float.IsFinite(weight) || weight <= 1e-4f || local >= palette.Length)
                {
                    weight = 0f;
                    local = 0;
                }

                joints[(v * 4) + k] = local < palette.Length ? palette[local] : (byte)0;
                weights[(v * 4) + k] = weight;
                total += weight;
            }

            if (total <= 0f)
            {
                var first = resource[indicesAt + (v * 4)];
                joints[v * 4] = first < palette.Length ? palette[first] : (byte)0;
                weights[v * 4] = 1f;
                total = 1f;
            }

            for (var k = 0; k < 4; k++)
            {
                weights[(v * 4) + k] /= total;
            }
        }

        return new XenonEntitySkin(hashes, joints, weights, candidates);
    }

    /// <summary>Entries shaped like a one-entry bone table: eight zero bytes, a hash, three bytes, index 0.</summary>
    private static uint[] SingleBoneCandidates(ReadOnlySpan<byte> data, int limit)
    {
        var found = new List<uint>();
        for (var at = 0x98; at + 8 <= limit && found.Count < 16; at += 4)
        {
            if (data[at + 7] == 0 && data.Slice(at - 8, 8).IndexOfAnyExcept((byte)0) < 0 && XenonEdb.U32(data, at) is var hash and not 0)
            {
                found.Add(hash);
            }
        }

        return found.ToArray();
    }

    /// <summary>The entity bone table: <paramref name="bones"/> 8-byte entries with indices 0.. in order and hashes ascending.</summary>
    private static uint[] BoneTable(ReadOnlySpan<byte> data, int bones, int limit)
    {
        for (var at = 0x90; at + (bones * 8) <= limit; at += 4)
        {
            if (data[at + 7] != 0 || data[at + 15] != 1)
            {
                continue;
            }

            var hashes = new uint[bones];
            var ok = true;
            for (var i = 0; i < bones && ok; i++)
            {
                hashes[i] = XenonEdb.U32(data, at + (i * 8));
                // A few tables list one hash twice (two entity bones for one skin bone).
                ok = data[at + (i * 8) + 7] == i && hashes[i] != 0 && (i == 0 || hashes[i] >= hashes[i - 1]);
            }

            if (ok)
            {
                return hashes;
            }
        }

        throw new InvalidDataException("the entity bone table was not found");
    }

    private static XenonSubmesh[] Submeshes(ReadOnlySpan<byte> data, int vertexCount, int indexCount, int limit, out int end, out int chainEnd)
    {
        var found = new List<XenonSubmesh>();
        var ends = new List<int>();
        chainEnd = 0;
        end = 0x90;
        for (var at = 0x90; at + SubmeshRecord <= limit; at += 4)
        {
            if (found.Count > 0 && at > end + 0x1000)
            {
                // Records sit together in the header; stop before the index and vertex data.
                break;
            }

            var flags = XenonEdb.U32(data, at);
            var triangles = (int)XenonEdb.U32(data, at + 4);
            var partBase = (int)XenonEdb.U32(data, at + 8);
            var first = (int)XenonEdb.U32(data, at + 12);
            var count = (int)XenonEdb.U32(data, at + 16);
            var firstIndex = (int)XenonEdb.U32(data, at + 20);
            var material = XenonEdb.U32(data, at + 24);
            if ((flags & 0x7FFF0000) != 0x00030000 || (flags & 0xFFFF) >= 0x1000 || triangles <= 0 || (material != 0 && material >> 24 != XenonEdb.MaterialKind)
                || partBase < 0 || first < 0 || count <= 0 || (long)partBase + first >= vertexCount
                || firstIndex < 0 || (long)firstIndex + (triangles * 3L) > indexCount)
            {
                continue;
            }

            // A few level parts claim a handful more vertices than the entity holds; keep them in range.
            count = Math.Min(count, vertexCount - partBase - first);
            end = at + SubmeshRecord;
            found.Add(new XenonSubmesh(triangles, partBase, first, count, firstIndex, material));
            ends.Add(at + SubmeshRecord);

            at += SubmeshRecord - 4;
        }

        // Records come in groups (parts, then whole-mesh or shadow copies). Use the first group, in file
        // order, whose records tile the index buffer from 0 to the end.
        for (var head = 0; head < found.Count; head++)
        {
            if (found[head].FirstIndex != 0)
            {
                continue;
            }

            var chain = new List<XenonSubmesh>();
            var covered = 0;
            for (var i = head; i < found.Count && covered < indexCount; i++)
            {
                if (found[i].FirstIndex == covered)
                {
                    chain.Add(found[i]);
                    covered += found[i].Triangles * 3;
                    chainEnd = ends[i];
                }
            }

            if (covered == indexCount)
            {
                return chain.ToArray();
            }
        }

        throw new InvalidDataException("No group of submesh records covers the index buffer.");
    }

    /// <summary>The index buffer is where every submesh's indices stay inside, and span most of, its own vertex range.</summary>
    private static int FindIndices(ReadOnlySpan<byte> data, XenonSubmesh[] submeshes, int indexCount, int vertexCount, int from, int relocationTable)
    {
        // The buffer normally ends just before the relocation table, or before the positions that skinned
        // meshes keep in front of it. Try those spots, then scan.
        foreach (var exact in new[] { true, false })
        {
            foreach (var end in new[] { relocationTable, relocationTable - (vertexCount * 12) })
            {
                for (var pad = 0; pad < 16; pad += 2)
                {
                    // Zero padding read as indices leaves a trailing 0 or a degenerate last triangle; real buffers do not end that way.
                    var start = end - pad - (indexCount * 2);
                    if (start >= from && XenonEdb.U16(data, start + (indexCount * 2) - 2) != 0
                        && !Degenerate(data, start + (indexCount * 2) - 6) && IndicesFit(data, submeshes, start, exact))
                    {
                        return start;
                    }
                }
            }
        }

        // First look for a buffer whose submeshes use their whole vertex range, then accept one that uses most of it.
        var found = FindIndices(data, submeshes, indexCount, from, exact: true);
        if (found < 0)
        {
            found = FindIndices(data, submeshes, indexCount, from, exact: false);
        }

        return found >= 0 ? found : throw new InvalidDataException("No index buffer matches the submesh records.");
    }

    private static int FindIndices(ReadOnlySpan<byte> data, XenonSubmesh[] submeshes, int indexCount, int from, bool exact)
    {
        for (var start = (from + 1) & ~1; start + (indexCount * 2) <= data.Length; start += 2)
        {
            if (IndicesFit(data, submeshes, start, exact))
            {
                return start;
            }
        }

        return -1;
    }

    private static bool Degenerate(ReadOnlySpan<byte> data, int at)
    {
        int a = XenonEdb.U16(data, at), b = XenonEdb.U16(data, at + 2), c = XenonEdb.U16(data, at + 4);
        return a == b || b == c || a == c;
    }

    private static bool IndicesFit(ReadOnlySpan<byte> data, XenonSubmesh[] submeshes, int start, bool exact)
    {
        // Cheap rejection first: the opening indices must be in range and not one repeated value.
        var head = submeshes[0];
        var sample = Math.Min(head.Triangles * 3, 24);
        var firstValue = XenonEdb.U16(data, start + (head.FirstIndex * 2));
        var varied = false;
        var inRange = true;
        for (var i = 0; i < sample && inRange; i++)
        {
            var value = XenonEdb.U16(data, start + ((head.FirstIndex + i) * 2));
            inRange = value >= head.FirstVertex && value < head.FirstVertex + head.VertexCount;
            varied |= value != firstValue;
        }

        if (!inRange || (!varied && head.VertexCount > 1))
        {
            return false;
        }

        var fits = true;
        foreach (var submesh in submeshes)
        {
            int low = int.MaxValue, high = -1;
            for (var i = 0; i < submesh.Triangles * 3 && fits; i++)
            {
                var index = XenonEdb.U16(data, start + ((submesh.FirstIndex + i) * 2));
                fits = index >= submesh.FirstVertex && index < submesh.FirstVertex + submesh.VertexCount;
                low = Math.Min(low, index);
                high = Math.Max(high, index);
            }

            // Nearly every vertex of a submesh is used, so its indices span most of the range; runs of zeros do not.
            fits = fits && (exact
                ? low == submesh.FirstVertex && high == submesh.FirstVertex + submesh.VertexCount - 1
                : high - low + 1 >= Math.Max(1, submesh.VertexCount * 9 / 10));
            if (!fits)
            {
                break;
            }
        }

        return fits;
    }

    /// <summary>
    /// Real positions are ordinary floats whose triangles are small next to the whole mesh; packed
    /// normals, indices or half floats read as float3 give denormals, NaNs or huge spikes. Returns the
    /// mean edge length over the mesh diagonal (lower is better), or double.MaxValue when it cannot be positions.
    /// </summary>
    private static double PositionScore(ReadOnlySpan<byte> data, int start, int count, XenonSubmesh[] submeshes, int indexStart)
    {
        if (start <= 0 || start + (count * 12L) > data.Length)
        {
            return double.MaxValue;
        }

        float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
        for (var i = 0; i < count; i++)
        {
            var at = start + (i * 12);
            float x = XenonEdb.F32(data, at), y = XenonEdb.F32(data, at + 4), z = XenonEdb.F32(data, at + 8);
            if (!Plausible(x) || !Plausible(y) || !Plausible(z))
            {
                return double.MaxValue;
            }

            minX = MathF.Min(minX, x); minY = MathF.Min(minY, y); minZ = MathF.Min(minZ, z);
            maxX = MathF.Max(maxX, x); maxY = MathF.Max(maxY, y); maxZ = MathF.Max(maxZ, z);
        }

        var diagonal = MathF.Sqrt(((maxX - minX) * (maxX - minX)) + ((maxY - minY) * (maxY - minY)) + ((maxZ - minZ) * (maxZ - minZ)));
        if (diagonal <= 0)
        {
            return count == 1 ? 0 : double.MaxValue;
        }

        double total = 0;
        var edges = 0;
        foreach (var submesh in submeshes)
        {
            for (var i = 0; i + 1 < submesh.Triangles * 3 && edges < 3000; i++)
            {
                if (i % 3 == 2)
                {
                    continue;
                }

                var a = start + ((submesh.VertexBase + XenonEdb.U16(data, indexStart + ((submesh.FirstIndex + i) * 2))) * 12);
                var b = start + ((submesh.VertexBase + XenonEdb.U16(data, indexStart + ((submesh.FirstIndex + i + 1) * 2))) * 12);
                float dx = XenonEdb.F32(data, a) - XenonEdb.F32(data, b);
                float dy = XenonEdb.F32(data, a + 4) - XenonEdb.F32(data, b + 4);
                float dz = XenonEdb.F32(data, a + 8) - XenonEdb.F32(data, b + 8);
                total += MathF.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
                edges++;
            }
        }

        var ratio = edges == 0 ? 0 : total / edges / diagonal;
        return ratio < 1.0 ? ratio : double.MaxValue;
    }

    private static bool Plausible(float value) => float.IsFinite(value) && !float.IsSubnormal(value) && MathF.Abs(value) < 1e5f;

    private static bool ReadUvs(ReadOnlySpan<byte> data, int start, Vec2[] uvs)
    {
        if (start < 0 || start + (uvs.Length * 4L) > data.Length)
        {
            return false;
        }

        for (var i = 0; i < uvs.Length; i++)
        {
            var u = (float)BitConverter.UInt16BitsToHalf(XenonEdb.U16(data, start + (i * 4)));
            var v = (float)BitConverter.UInt16BitsToHalf(XenonEdb.U16(data, start + (i * 4) + 2));
            if (!float.IsFinite(u) || !float.IsFinite(v) || MathF.Abs(u) > 64 || MathF.Abs(v) > 64)
            {
                return false;
            }

            uvs[i] = new Vec2(u, v);
        }

        return true;
    }
}
