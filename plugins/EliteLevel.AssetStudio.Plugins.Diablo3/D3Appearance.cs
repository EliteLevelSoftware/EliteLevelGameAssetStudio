using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Diablo3;

/// <summary>Offsets of one console Appearance layout (data offsets; see docs/formats/diablo3/README.md).</summary>
public sealed record AppearanceLayout(
    string Name,
    int BoneStride,
    int BoneParent,
    int BoneBindPosition,
    int SubObjectStride,
    int SubObjectMaterial,
    int SubObjectGeometry,
    int SubObjectOrigin,
    int SubObjectScale,
    int MaterialCount,
    int Materials,
    int MaterialStride,
    int StateTextures,
    int TextureStride,
    int TextureSno,
    bool SplitStreams)
{
    /// <summary>Xbox 360 (big-endian) and Switch (little-endian) share one layout.</summary>
    public static AppearanceLayout Unified { get; } = new("Xbox 360 / Switch", 256, 0x08, 0x44, 240, 0x64, 0xB8, 0xD8, 0xE4, 0x16C, 0x170, 24, 0x64, 32, 0x18, false);

    public static AppearanceLayout PS3 { get; } = new("PS3", 176, 0x04, 0x40, 308, 0xC8, 0x100, 0x118, 0x124, 0x17C, 0x180, 20, 0x44, 24, 0x14, true);
}

public sealed record D3Model(ModelAsset Model, int[] TextureSnos, AppearanceLayout Layout);

/// <summary>
/// Console Appearance SNO (.app): the game's models. Bones, mesh pieces and materials keep the PC order, but names
/// are 32-bit hashes, vertices are 16-bit positions with a per-piece origin and scale, and the PS3 splits vertices
/// into separate streams. The model is Z-up in the file and is returned Y-up.
/// </summary>
public static class D3Appearance
{
    private const int BoneCount = 0x14;
    private const int Bones = 0x18;
    private const int SubObjectCount = 0x60;
    private const int SubObjects = 0x64;
    private const int DiffuseSlot = 1;

    // Xbox 360 / Switch static pieces (no geometry block): one index buffer shared by every static piece, in order.
    private const int StaticIndexBuffer = 0x210;
    private const int StaticIndexCount = 0x28;
    private const int StaticVertexCount = 0xA0;
    private const int StaticVertices = 0xB0;

    private const int SplitBatchSize = 0xA0;

    public static AppearanceLayout? DetectLayout(SnoFile sno)
    {
        var count = sno.I32(SubObjectCount);
        var (_, size) = sno.Pointer(SubObjects);
        if (count <= 0 || size <= 0 || size % count != 0)
        {
            return null;
        }

        return (size / count) switch
        {
            240 => AppearanceLayout.Unified,
            308 => AppearanceLayout.PS3,
            _ => null
        };
    }

    public static D3Model Read(byte[] data, string name)
    {
        var sno = new SnoFile(data);
        var layout = DetectLayout(sno)
            ?? throw new InvalidDataException("This appearance has no mesh pieces, or a layout this version does not know.");
        var skeleton = ReadSkeleton(sno, layout);
        var (materialHashes, materialTextures) = ReadMaterials(sno, layout);
        var textureSnos = materialTextures.Where(sno => sno > 0).Distinct().ToArray();
        var materials = materialHashes
            .Select((hash, i) => new MaterialSlot(
                $"material {hash:x8}",
                materialTextures[i] > 0 ? Array.IndexOf(textureSnos, materialTextures[i]) : null,
                BlendMode.Opaque,
                1f,
                materialTextures[i] > 0 ? $"Diffuse texture SNO {materialTextures[i]}." : "No diffuse texture."))
            .ToList();

        var vertices = new List<MeshVertex>();
        var surfaces = new List<MeshSurface>();
        var count = sno.I32(SubObjectCount);
        var (table, _) = sno.Pointer(SubObjects);
        var staticCursor = 0;
        for (var i = 0; i < count; i++)
        {
            var at = table + (i * layout.SubObjectStride);
            var hash = sno.U32(at + layout.SubObjectMaterial);
            var material = Array.IndexOf(materialHashes, hash);
            if (material < 0)
            {
                material = materials.Count;
                materials.Add(new MaterialSlot($"material {hash:x8}", null, BlendMode.Opaque, 1f, "Not in the material list."));
            }

            var first = vertices.Count;
            var indices = layout.SplitStreams
                ? ReadSplitPiece(sno, layout, at, vertices)
                : ReadUnifiedPiece(sno, layout, at, vertices, ref staticCursor);
            if (indices.Length == 0)
            {
                continue;
            }

            surfaces.Add(new MeshSurface($"piece {i}", indices.Select(index => index + first).ToArray(), material, false));
        }

        if (surfaces.Count == 0)
        {
            throw new InvalidDataException("No mesh piece of this appearance has geometry.");
        }

        var note = $"{layout.Name} layout, {surfaces.Count} pieces. Console builds keep bone and material names as hashes.";
        var model = new ModelAsset(name, vertices.ToArray(), surfaces.ToArray(), materials.ToArray(), skeleton, null, note);
        return new D3Model(model, textureSnos, layout);
    }

    private static Skeleton? ReadSkeleton(SnoFile sno, AppearanceLayout layout)
    {
        var count = sno.I32(BoneCount);
        var (table, size) = sno.Pointer(Bones);
        if (count <= 0 || size < count * layout.BoneStride)
        {
            return null;
        }

        var world = new Vec3[count];
        var bones = new Bone[count];
        for (var i = 0; i < count; i++)
        {
            var at = table + (i * layout.BoneStride);
            var parent = sno.I32(at + layout.BoneParent);
            if (parent < -1 || parent >= i)
            {
                parent = -1;
            }

            world[i] = YUp(sno.F32(at + layout.BoneBindPosition), sno.F32(at + layout.BoneBindPosition + 4), sno.F32(at + layout.BoneBindPosition + 8));
            var local = parent < 0 ? world[i] : new Vec3(world[i].X - world[parent].X, world[i].Y - world[parent].Y, world[i].Z - world[parent].Z);
            bones[i] = new Bone(i, parent, $"bone {sno.U32(at):x8}", world[i], local);
        }

        return new Skeleton(bones);
    }

    /// <summary>Material hashes and, per material, the diffuse texture SNO of the first look (0 when there is none).</summary>
    private static (uint[] Hashes, int[] Diffuse) ReadMaterials(SnoFile sno, AppearanceLayout layout)
    {
        var count = sno.I32(layout.MaterialCount);
        var (table, size) = sno.Pointer(layout.Materials);
        if (count <= 0 || size < count * layout.MaterialStride)
        {
            return ([], []);
        }

        var hashes = new uint[count];
        var diffuse = new int[count];
        for (var i = 0; i < count; i++)
        {
            var at = table + (i * layout.MaterialStride);
            hashes[i] = sno.U32(at);
            var (state, stateSize) = sno.Pointer(at + 8);
            if (stateSize == 0)
            {
                continue;
            }

            var (textures, textureSize) = sno.Pointer(state + layout.StateTextures);
            var fallback = 0;
            for (var t = 0; t + layout.TextureStride <= textureSize; t += layout.TextureStride)
            {
                var slot = sno.I32(textures + t);
                var id = sno.I32(textures + t + layout.TextureSno);
                if (id <= 0)
                {
                    continue;
                }

                if (slot == DiffuseSlot)
                {
                    diffuse[i] = id;
                    break;
                }

                fallback = fallback == 0 ? id : fallback;
            }

            if (diffuse[i] == 0)
            {
                diffuse[i] = fallback;
            }
        }

        return (hashes, diffuse);
    }

    /// <summary>Xbox 360 and Switch: one interleaved stream with the position, normal and UV.</summary>
    private static int[] ReadUnifiedPiece(SnoFile sno, AppearanceLayout layout, int at, List<MeshVertex> vertices, ref int staticCursor)
    {
        var (geometry, geometrySize) = sno.Pointer(at + layout.SubObjectGeometry);
        if (geometrySize == 0)
        {
            return ReadStaticPiece(sno, layout, at, vertices, ref staticCursor);
        }

        if (geometrySize < 0x48)
        {
            return [];
        }

        var count = sno.I32(geometry + 0x18);
        var (stream, streamSize) = sno.Pointer(geometry + 0x28);
        var indexCount = sno.I32(geometry + 0x30);
        var (indices, indexSize) = sno.Pointer(geometry + 0x40);
        if (count <= 0 || streamSize / count < 24 || indexSize < indexCount * 2)
        {
            return [];
        }

        var stride = streamSize / count;
        var (origin, scale) = Quantization(sno, layout, at);
        for (var v = 0; v < count; v++)
        {
            var p = stream + (v * stride);
            vertices.Add(Vertex(sno, origin, scale, p, p + 8, p + 20));
        }

        return Triangles(sno, indices, indexCount, count);
    }

    /// <summary>Xbox 360 and Switch static piece: its own vertex stream, indices taken in order from the shared buffer.</summary>
    private static int[] ReadStaticPiece(SnoFile sno, AppearanceLayout layout, int at, List<MeshVertex> vertices, ref int staticCursor)
    {
        var count = sno.I32(at + StaticVertexCount);
        var (stream, streamSize) = sno.Pointer(at + StaticVertices);
        var indexCount = sno.I32(at + StaticIndexCount);
        var (buffer, bufferSize) = sno.Pointer(StaticIndexBuffer);
        if (count <= 0 || indexCount <= 0 || streamSize / count < 24 || staticCursor + (indexCount * 2L) > bufferSize)
        {
            return [];
        }

        var indices = buffer + staticCursor;
        staticCursor += indexCount * 2;
        var stride = streamSize / count;
        var (origin, scale) = Quantization(sno, layout, at);
        for (var v = 0; v < count; v++)
        {
            var p = stream + (v * stride);
            vertices.Add(Vertex(sno, origin, scale, p, p + 8, p + 20));
        }

        return Triangles(sno, indices, indexCount, count);
    }

    /// <summary>
    /// PS3: positions in one stream and colour and UV in another. Skinned pieces keep the normal with the position
    /// (10-byte stride, 16-byte attributes, UV at 8); static pieces keep it with the attributes (6 / 20, normal at 0, UV at 12).
    /// </summary>
    private static int[] ReadSplitPiece(SnoFile sno, AppearanceLayout layout, int at, List<MeshVertex> vertices)
    {
        // A PS3 piece is split into batches (one per bone palette), each a 0xA0 block with its own streams.
        var (blocks, blocksSize) = sno.Pointer(at + layout.SubObjectGeometry);
        var output = new List<int>();
        var pieceStart = vertices.Count;
        var (origin, scale) = Quantization(sno, layout, at);
        for (var geometry = blocks; geometry + SplitBatchSize <= blocks + blocksSize; geometry += SplitBatchSize)
        {
            var batchBase = vertices.Count - pieceStart;
            foreach (var index in ReadSplitBatch(sno, geometry, origin, scale, vertices))
            {
                output.Add(index + batchBase);
            }
        }

        return output.ToArray();
    }

    private static int[] ReadSplitBatch(SnoFile sno, int geometry, Vec3 origin, Vec3 scale, List<MeshVertex> vertices)
    {
        var indexCount = sno.I32(geometry + 0x10);
        var (indices, indexSize) = sno.Pointer(geometry + 0x18);
        var count = sno.I32(geometry + 0x24);
        var (positions, positionSize) = sno.Pointer(geometry + 0x2C);
        var (attributes, attributeSize) = sno.Pointer(geometry + 0x6C);
        if (count <= 0 || positionSize / count < 6 || attributeSize / count < 12 || indexSize < indexCount * 2)
        {
            return [];
        }

        var positionStride = positionSize / count;
        var attributeStride = attributeSize / count;
        var normalWithPosition = positionStride >= 9;
        if (!normalWithPosition && attributeStride < 16)
        {
            return [];
        }

        for (var v = 0; v < count; v++)
        {
            var p = positions + (v * positionStride);
            var a = attributes + (v * attributeStride);
            vertices.Add(normalWithPosition
                ? Vertex(sno, origin, scale, p, p + 6, a + 8)
                : Vertex(sno, origin, scale, p, a, a + 12));
        }

        return Triangles(sno, indices, indexCount, count);
    }

    private static (Vec3 Origin, Vec3 Scale) Quantization(SnoFile sno, AppearanceLayout layout, int at) =>
        (new Vec3(sno.F32(at + layout.SubObjectOrigin), sno.F32(at + layout.SubObjectOrigin + 4), sno.F32(at + layout.SubObjectOrigin + 8)),
         new Vec3(sno.F32(at + layout.SubObjectScale), sno.F32(at + layout.SubObjectScale + 4), sno.F32(at + layout.SubObjectScale + 8)));

    /// <summary>16-bit position in the file's byte order, normal as (b - 127) / 127, UV as little-endian (u - 32768) / 512.</summary>
    private static MeshVertex Vertex(SnoFile sno, Vec3 origin, Vec3 scale, int position, int normal, int uv)
    {
        var x = origin.X + (sno.I16(position) * scale.X);
        var y = origin.Y + (sno.I16(position + 2) * scale.Y);
        var z = origin.Z + (sno.I16(position + 4) * scale.Z);
        var n = sno.Span(normal, 3);
        var t = sno.Span(uv, 4);
        var u = ((t[0] | (t[1] << 8)) - 32768) / 512f;
        var w = ((t[2] | (t[3] << 8)) - 32768) / 512f;
        return new MeshVertex(
            YUp(x, y, z),
            YUp((n[0] - 127) / 127f, (n[1] - 127) / 127f, (n[2] - 127) / 127f),
            new Vec2(u, w),
            new Vec4(1, 1, 1, 1));
    }

    private static int[] Triangles(SnoFile sno, int indices, int indexCount, int vertexCount)
    {
        var output = new List<int>(indexCount);
        for (var i = 0; i + 2 < indexCount; i += 3)
        {
            var a = sno.U16(indices + (i * 2));
            var b = sno.U16(indices + (i * 2) + 2);
            var c = sno.U16(indices + (i * 2) + 4);
            if (a < vertexCount && b < vertexCount && c < vertexCount)
            {
                output.Add(a);
                output.Add(b);
                output.Add(c);
            }
        }

        return output.ToArray();
    }

    /// <summary>Diablo III is Z-up; the host is Y-up.</summary>
    private static Vec3 YUp(float x, float y, float z) => new(x, z, -y);
}
