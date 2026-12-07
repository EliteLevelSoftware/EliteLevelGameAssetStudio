using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

public sealed class EdbContents
{
    public required uint Hash { get; init; }
    public required uint Version { get; init; }
    public List<ModelAsset> Models { get; } = [];
    public List<TextureAsset> Textures { get; } = [];
    public List<AnimationClip> Animations { get; } = [];
    public List<MapAsset> Maps { get; } = [];
    public List<string> Notes { get; } = [];
}

public static class EdbFile
{
    public static bool IsEdb(ReadOnlySpan<byte> data) =>
        data.Length >= 12 && (data[0] == 0x4D && data[1] == 0x4F && data[2] == 0x45 && data[3] == 0x47
            || data[0] == 0x47 && data[1] == 0x45 && data[2] == 0x4F && data[3] == 0x4D);

    public static EdbContents Read(ReadOnlySpan<byte> data, GameProfile profile, IReadOnlyDictionary<uint, string>? names = null)
    {
        if (!IsEdb(data))
        {
            throw new InvalidDataException("This is not an EDB (GEOM) file.");
        }

        var big = data[0] == 0x47;
        var bin = new Bin(data, big);
        var version = bin.U32(8);
        var contents = new EdbContents { Hash = bin.U32(4), Version = version };
        if (big || version != 252)
        {
            contents.Notes.Add(big
                ? "Big-endian EDB layout is not read as PC geometry."
                : $"EDB version {version} is not the v252 layout this plugin reads.");
            return contents;
        }

        try
        {
            ReadTextures(bin, contents, names);
        }
        catch (Exception ex) when (Recoverable(ex))
        {
            contents.Notes.Add($"Textures skipped: {ex.Message}");
        }

        (ModelAsset? Model, int[] Parts)[] built = [];
        try
        {
            built = ReadEntities(bin, profile, contents, names);
            ApplySkins(bin, contents, built);
        }
        catch (Exception ex) when (Recoverable(ex))
        {
            contents.Notes.Add($"Meshes or skins skipped: {ex.Message}");
        }

        foreach (var item in built)
        {
            if (item.Model is not null)
            {
                contents.Models.Add(item.Model);
            }
        }

        try
        {
            ReadAnimations(data, profile, contents, names);
        }
        catch (Exception ex) when (Recoverable(ex))
        {
            contents.Notes.Add($"Animations skipped: {ex.Message}");
        }

        try
        {
            ReadMaps(bin, contents, names);
            if (HashArray(bin, 0xB0).Count > 0)
            {
                contents.Notes.Add("The material list is present and its records are not decoded.");
            }
        }
        catch (Exception ex) when (Recoverable(ex))
        {
            contents.Notes.Add($"Maps skipped: {ex.Message}");
        }

        return contents;
    }

    /// <summary>A section that fails is reported and skipped; the rest of the file still loads.</summary>
    internal static bool Recoverable(Exception ex) =>
        ex is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException;

    private static bool ReadTextures(Bin bin, EdbContents contents, IReadOnlyDictionary<uint, string>? names)
    {
        foreach (var item in Refs(bin, 0xB8, 28))
        {
            var label = Names.DisplayHash(item.Hash, names);
            try
            {
                contents.Textures.Add(ReadTexture(bin, item.Address, label));
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                contents.Notes.Add($"Texture {label}: {ex.Message}");
                contents.Textures.Add(new TextureAsset(label, 0, 0, 0, null, false, "unreadable", null, ex.Message));
            }
        }

        return true;
    }

    private static (ModelAsset? Model, int[] Parts)[] ReadEntities(Bin bin, GameProfile profile, EdbContents contents, IReadOnlyDictionary<uint, string>? names)
    {
        var entities = Refs(bin, 0x50, 20);
        var built = new (ModelAsset? Model, int[] Parts)[entities.Count];
        for (var i = 0; i < entities.Count; i++)
        {
            try
            {
                built[i] = ReadEntity(bin, profile, entities[i].Address, Names.DisplayHash(entities[i].Hash, names), []);
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                contents.Notes.Add($"Entity {i}: {ex.Message}");
            }
        }

        return built;
    }

    private static void ApplySkins(Bin bin, EdbContents contents, (ModelAsset? Model, int[] Parts)[] built)
    {
        foreach (var skin in ReadSkins(bin))
        {
            if (skin.Entity < 0 || skin.Entity >= built.Length || built[skin.Entity].Model is null)
            {
                continue;
            }

            var (model, parts) = built[skin.Entity];
            if (model is null || skin.Parts != parts.Length)
            {
                contents.Notes.Add($"Skin for entity {skin.Entity} has {skin.Parts} parts and the mesh has {parts.Length}.");
                continue;
            }

            var weights = new List<VertexSkin>();
            for (var part = 0; part < parts.Length; part++)
            {
                weights.AddRange(ReadWeights(bin, bin.Rel(skin.PartTable + 4 * part), parts[part]));
            }

            built[skin.Entity] = (model with { Skeleton = skin.Skeleton, Skin = weights.ToArray() }, parts);
        }
    }

    private static void ReadAnimations(ReadOnlySpan<byte> data, GameProfile profile, EdbContents contents, IReadOnlyDictionary<uint, string>? names)
    {
        foreach (var entry in AnimationDecoder.Entries(data))
        {
            try
            {
                var decoded = AnimationDecoder.Decode(data, entry);
                contents.Animations.Add(ToClip(decoded, profile, names));
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                contents.Notes.Add($"Animation 0x{entry.Hash:X8}: {ex.Message}");
            }
        }

    }

    private static void ReadMaps(Bin bin, EdbContents contents, IReadOnlyDictionary<uint, string>? names)
    {
        foreach (var map in Refs(bin, 0x70, 16))
        {
            var label = Names.DisplayHash(map.Hash, names);
            try
            {
                contents.Maps.Add(ReadMap(bin, map.Address, label));
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                contents.Notes.Add($"Map {label}: {ex.Message}");
            }
        }

    }

    internal static TextureAsset ReadTexture(Bin bin, int address, string name)
    {
        var width = bin.U16(address);
        var height = bin.U16(address + 2);
        var depth = bin.U16(address + 4);
        var format = bin.U8(address + 0x13);
        var frameCount = bin.U8(address + 0x0C);
        var imageCount = bin.U8(address + 0x0D);
        var cursor = address + 0x1C;
        uint? external = null;
        if (bin.U32(8) >= 250)
        {
            var link = bin.I32(cursor);
            cursor += 4;
            if (link != -1)
            {
                external = unchecked((uint)link);
            }
        }

        cursor += 8;
        if (external is not null)
        {
            return new TextureAsset(name, width, height, 0, null, false, PcPixels.NameOf(format), external, "Frame 0 is a texture in another file.");
        }

        if (format == PcPixels.Argb4)
        {
            return new TextureAsset(name, width, height, frameCount, null, false, "ARGB4", null, "ARGB4 is not decoded.");
        }

        if (imageCount == 0 || width <= 0 || height <= 0 || depth == 0)
        {
            return new TextureAsset(name, width, height, frameCount, null, false, PcPixels.NameOf(format), null, depth == 0 ? "Texture depth is 0." : null);
        }

        var size = PcPixels.DataSize(width, height, depth, format);
        var frameAt = cursor + bin.I32(cursor);
        if (frameAt < 0 || size <= 0 || frameAt + size > bin.Length)
        {
            return new TextureAsset(name, width, height, frameCount, null, false, PcPixels.NameOf(format), null, "Texture pixels are outside the file.");
        }

        var decoded = PcPixels.TryDecode(bin.Data.Slice(frameAt, size), width, height, format, out var rgba);
        return new TextureAsset(name, width, height, Math.Max(frameCount, imageCount), decoded ? rgba : null, decoded, PcPixels.NameOf(format), null, null);
    }

    private static (ModelAsset? Model, int[] Parts) ReadEntity(Bin bin, GameProfile profile, int address, string label, HashSet<int> stack)
    {
        if (!stack.Add(address))
        {
            throw new InvalidDataException("Entity references itself.");
        }

        try
        {
            return bin.U32(address) switch
            {
                0x601 => (ReadMesh(bin, profile, address, label), [VertexCount(bin, address)]),
                0x603 => ReadSplit(bin, profile, address, label, stack),
                0x606 => (ReadInstance(bin, profile, address, label), []),
                0x607 => (ReadNavMesh(bin, address, label), []),
                0x608 => (new ModelAsset(label, [], [], [], null, null, "Map zone. The refptr to render geometry is not decoded."), []),
                _ => (null, [])
            };
        }
        finally
        {
            stack.Remove(address);
        }
    }

    private static int VertexCount(Bin bin, int address) => Math.Max(0, (int)bin.U32(address + 0x78));

    private static (ModelAsset Model, int[] Parts) ReadSplit(Bin bin, GameProfile profile, int address, string label, HashSet<int> stack)
    {
        var count = (int)bin.U32(address + 0x54);
        if (count is < 0 or > 1024)
        {
            throw new InvalidDataException($"Split has {count} children.");
        }

        var vertices = new List<MeshVertex>();
        var surfaces = new List<MeshSurface>();
        var materials = new List<MaterialSlot>();
        var parts = new List<int>();
        for (var i = 0; i < count; i++)
        {
            var child = ReadEntity(bin, profile, bin.Rel(address + 0x5C + 4 * i), label, stack);
            if (child.Model is null)
            {
                continue;
            }

            var shift = vertices.Count;
            vertices.AddRange(child.Model.Vertices);
            parts.AddRange(child.Parts);
            foreach (var surface in child.Model.Surfaces)
            {
                var material = surface.MaterialIndex >= 0 && surface.MaterialIndex < child.Model.Materials.Length
                    ? child.Model.Materials[surface.MaterialIndex]
                    : new MaterialSlot(surface.Name, null, BlendMode.Opaque, 1f, null);
                var materialIndex = materials.Count;
                materials.Add(material);
                surfaces.Add(surface with { Indices = surface.Indices.Select(index => index + shift).ToArray(), MaterialIndex = materialIndex });
            }
        }

        return (new ModelAsset(label, vertices.ToArray(), surfaces.ToArray(), materials.ToArray(), null, null, "Split entity."), parts.ToArray());
    }

    private static ModelAsset ReadMesh(Bin bin, GameProfile profile, int address, string label)
    {
        var flags = bin.U32(address + 4);
        var stripCount = (int)bin.U32(address + 0x74);
        var vertexCount = (int)bin.U32(address + 0x78);
        var indexCount = (int)bin.U32(address + 0x80);
        if (vertexCount is < 0 or > 1_000_000 || stripCount is < 0 or > 1_000_000 || indexCount < 0)
        {
            throw new InvalidDataException("Mesh counts are not usable.");
        }

        var positions = new MeshVertex[vertexCount];
        if (vertexCount > 0 && bin.I32(address + 0x5C) != 0)
        {
            var vertexAt = bin.Rel(address + 0x5C);
            var stride = profile.AweMeshLayout ? 32 : 24;
            for (var i = 0; i < vertexCount; i++)
            {
                var at = vertexAt + i * stride;
                var position = new Vec3(bin.F32(at), bin.F32(at + 4), bin.F32(at + 8));
                var normal = profile.AweMeshLayout
                    ? new Vec3(bin.F32(at + 12), bin.F32(at + 16), bin.F32(at + 20))
                    : Vec3.Zero;
                var uv = profile.AweMeshLayout
                    ? new Vec2(bin.F32(at + 24), bin.F32(at + 28))
                    : new Vec2(bin.F32(at + 16), bin.F32(at + 20));
                positions[i] = new MeshVertex(position, normal, uv, new Vec4(1, 1, 1, 1));
            }
        }

        if (vertexCount > 0 && bin.I32(address + 0x60) != 0)
        {
            var colorAt = bin.Rel(address + 0x60);
            var scale = profile.VertexColorScale;
            for (var i = 0; i < vertexCount; i++)
            {
                var at = colorAt + i * 4;
                var color = new Vec4(
                    MathF.Min(1f, bin.U8(at + 2) / 255f * scale),
                    MathF.Min(1f, bin.U8(at + 1) / 255f * scale),
                    MathF.Min(1f, bin.U8(at) / 255f * scale),
                    bin.U8(at + 3) / 255f);
                positions[i] = positions[i] with { Color = color };
            }
        }

        var indices = new ushort[indexCount];
        if (indexCount > 0 && bin.I32(address + 0x6C) != 0)
        {
            var indexAt = bin.Rel(address + 0x6C);
            for (var i = 0; i < indexCount; i++)
            {
                indices[i] = bin.U16(indexAt + 2 * i);
            }
        }

        var textureList = Array.Empty<ushort>();
        if (bin.I32(address + 0x54) != 0)
        {
            var listAt = bin.Rel(address + 0x54);
            var textureCount = bin.U16(listAt);
            textureList = new ushort[textureCount];
            for (var i = 0; i < textureCount; i++)
            {
                textureList[i] = bin.U16(listAt + 2 + 2 * i);
            }
        }

        var surfaces = new List<MeshSurface>();
        var materials = new List<MaterialSlot>();
        var stripStride = profile.AweMeshLayout ? 16 : 20;
        if (stripCount > 0 && bin.I32(address + 0x58) != 0)
        {
            var stripAt = bin.Rel(address + 0x58);
            var cursor = 0;
            for (var strip = 0; strip < stripCount; strip++)
            {
                var at = stripAt + strip * stripStride;
                var triCount = (int)bin.U32(at);
                if (triCount < 1)
                {
                    break;
                }

                var textureIndex = bin.I32(at + 4);
                var stripFlags = bin.U16(at + 12);
                var collision = profile.SkipNeverDrawnStrips && (stripFlags & 0x10) != 0;
                var resolved = (flags & 1) != 0
                    ? textureIndex >= 0 && textureIndex < textureList.Length ? textureList[textureIndex] : -1
                    : textureIndex;
                var local = new List<int>(triCount * 3);
                for (var triangle = 0; triangle < triCount; triangle++)
                {
                    var index = cursor + triangle;
                    if (index + 2 >= indices.Length)
                    {
                        throw new InvalidDataException("A strip runs past the index buffer.");
                    }

                    var first = indices[index];
                    var second = indices[index + 1];
                    var third = indices[index + 2];
                    if ((triangle & 1) == 0)
                    {
                        local.Add(third);
                        local.Add(second);
                        local.Add(first);
                    }
                    else
                    {
                        local.Add(first);
                        local.Add(second);
                        local.Add(third);
                    }
                }

                cursor += triCount + 2;
                var materialIndex = materials.Count;
                materials.Add(new MaterialSlot(
                    collision ? "collision" : $"texture-{resolved}",
                    resolved >= 0 ? resolved : null,
                    BlendMode.Opaque,
                    profile.VertexColorScale,
                    collision ? "Strip flag 0x10 is never drawn." : null));
                surfaces.Add(new MeshSurface(collision ? "collision" : $"strip-{strip}", local.ToArray(), materialIndex, collision));
            }
        }

        return new ModelAsset(label, positions, surfaces.ToArray(), materials.ToArray(), null, null, null);
    }

    private static ModelAsset ReadInstance(Bin bin, GameProfile profile, int address, string label)
    {
        var primitives = (int)bin.U32(address + 0x54);
        var texture = (int)bin.U32(address + 0x58);
        var blend = bin.U16(address + 0x5E);
        var count = Math.Max(0, primitives + 2);
        var points = new MeshVertex[count];
        var scale = profile.VertexColorScale;
        for (var i = 0; i < count; i++)
        {
            var at = address + 0x60 + i * 36;
            points[i] = new MeshVertex(
                new Vec3(bin.F32(at), bin.F32(at + 4), bin.F32(at + 8)),
                new Vec3(bin.F32(at + 12), bin.F32(at + 16), bin.F32(at + 20)),
                new Vec2(bin.F32(at + 28), bin.F32(at + 32)),
                new Vec4(
                    MathF.Min(1f, bin.U8(at + 26) / 255f * scale),
                    MathF.Min(1f, bin.U8(at + 25) / 255f * scale),
                    MathF.Min(1f, bin.U8(at + 24) / 255f * scale),
                    bin.U8(at + 27) / 255f));
        }

        var indices = new int[Math.Max(0, primitives) * 3];
        for (var triangle = 0; triangle < primitives; triangle++)
        {
            var slot = triangle * 3;
            if ((triangle & 1) == 0)
            {
                indices[slot] = triangle + 2;
                indices[slot + 1] = triangle + 1;
                indices[slot + 2] = triangle;
            }
            else
            {
                indices[slot] = triangle;
                indices[slot + 1] = triangle + 1;
                indices[slot + 2] = triangle + 2;
            }
        }

        var mode = blend switch
        {
            1 => BlendMode.Additive,
            2 => BlendMode.ReverseSubtract,
            _ => BlendMode.Alpha
        };
        return new ModelAsset(
            label,
            points,
            [new MeshSurface("billboard", indices, 0, false)],
            [new MaterialSlot($"texture-{texture}", texture, mode, scale, "Camera-facing instance.")],
            null,
            null,
            "Instance entity.");
    }

    private static ModelAsset ReadNavMesh(Bin bin, int address, string label)
    {
        var vertexCount = (int)bin.U32(address + 0x6C);
        var triangleCount = (int)bin.U32(address + 0x70);
        if (bin.I32(address + 0x78) == 0)
        {
            throw new InvalidDataException("Navmesh has no vertices.");
        }

        var vertexAt = bin.Rel(address + 0x78);
        var points = new MeshVertex[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            var at = vertexAt + i * 12;
            points[i] = new MeshVertex(
                new Vec3(bin.F32(at), bin.F32(at + 4), bin.F32(at + 8)),
                new Vec3(0, 1, 0),
                new Vec2(0, 0),
                new Vec4(0.4f, 0.8f, 0.4f, 1));
        }

        var triangleAt = bin.Rel(address + 0x7C);
        var indices = new int[triangleCount * 3];
        for (var i = 0; i < triangleCount; i++)
        {
            var at = triangleAt + i * 16;
            indices[i * 3] = (int)(bin.U32(at) & 0xFFFFF);
            indices[i * 3 + 1] = (int)(bin.U32(at + 4) & 0xFFFFF);
            indices[i * 3 + 2] = (int)(bin.U32(at + 8) & 0xFFFFF);
        }

        return new ModelAsset(
            label,
            points,
            [new MeshSurface("navmesh", indices, 0, false)],
            [new MaterialSlot("navmesh", null, BlendMode.Opaque, 1f, "AI walk mesh.")],
            null,
            null,
            "Navmesh.");
    }

    private static MapAsset ReadMap(Bin bin, int address, string name)
    {
        const string Note = "The BSP selects a zone and stores no render geometry. Zone and placement offsets in the loaded object are not the same as this file layout, and that difference is unresolved.";
        if (bin.I32(address + 4) == 0)
        {
            return new MapAsset(name, 0, 0, Note);
        }

        var tree = BspTree.Read(bin, bin.Rel(address + 4));
        return new MapAsset(name, tree.Nodes.Length, tree.ZoneLeaves, Note);
    }

    private readonly record struct SkinSource(int Entity, int Parts, int PartTable, Skeleton Skeleton);

    private static List<SkinSource> ReadSkins(Bin bin)
    {
        var sources = new List<SkinSource>();
        foreach (var item in Refs(bin, 0x60, 36))
        {
            var bones = (int)bin.U32(item.Address + 4);
            if (bones is <= 0 or > 1024 || bin.I32(item.Address + 0x48) == 0 || bin.I32(item.Address + 0x40) == 0)
            {
                continue;
            }

            var worldAt = bin.Rel(item.Address + 0x40);
            var localAt = bin.Rel(item.Address + 0x44);
            var hierarchyAt = bin.Rel(item.Address + 0x48);
            var skeleton = new Bone[bones];
            for (var bone = 0; bone < bones; bone++)
            {
                var parent = bin.U16(hierarchyAt + bone * 8);
                skeleton[bone] = new Bone(
                    bone,
                    parent == 0xFFFF ? -1 : parent,
                    $"bone_{bone}",
                    new Vec3(bin.F32(worldAt + bone * 16), bin.F32(worldAt + bone * 16 + 4), bin.F32(worldAt + bone * 16 + 8)),
                    new Vec3(bin.F32(localAt + bone * 16), bin.F32(localAt + bone * 16 + 4), bin.F32(localAt + bone * 16 + 8)));
            }

            Collect(bin, item.Address + 0x68, new Skeleton(skeleton), sources);
            Collect(bin, item.Address + 0x70, new Skeleton(skeleton), sources);
        }

        return sources;
    }

    private static void Collect(Bin bin, int field, Skeleton skeleton, List<SkinSource> sources)
    {
        var count = bin.I32(field);
        if (count <= 0 || bin.I32(field + 4) == 0)
        {
            return;
        }

        var data = bin.Rel(field + 4);
        for (var i = 0; i < count; i++)
        {
            var record = data + i * 20;
            if (bin.I32(record) == 0)
            {
                continue;
            }

            sources.Add(new SkinSource(
                (int)(bin.U32(record + 12) & 0xFFFFFF),
                (int)bin.U32(record + 4),
                bin.Rel(record),
                skeleton));
        }
    }

    private static List<VertexSkin> ReadWeights(Bin bin, int part, int vertices)
    {
        var paletteCount = (int)bin.U32(part);
        var paletteAt = bin.Rel(part + 4);
        var weightsAt = bin.Rel(part + 8);
        var palette = new byte[paletteCount];
        for (var i = 0; i < paletteCount; i++)
        {
            palette[i] = bin.U8(paletteAt + i);
        }

        var skins = new List<VertexSkin>(vertices);
        for (var vertex = 0; vertex < vertices; vertex++)
        {
            var at = weightsAt + vertex * 20;
            var influences = new List<Influence>(4);
            for (var slot = 0; slot < 4; slot++)
            {
                var index = bin.U8(at + slot);
                if (index % 3 != 0)
                {
                    throw new InvalidDataException("A skin index is not a multiple of 3.");
                }

                var paletteSlot = index / 3;
                var joint = paletteSlot < palette.Length ? palette[paletteSlot] : 0;
                influences.Add(new Influence(joint, bin.F32(at + 4 + 4 * slot)));
            }

            var top = SkinWeights.TopFour(influences);
            skins.Add(new VertexSkin(top.J0, top.J1, top.J2, top.J3, top.W0, top.W1, top.W2, top.W3));
        }

        return skins;
    }

    private static AnimationClip ToClip(DecodedAnimation decoded, GameProfile profile, IReadOnlyDictionary<uint, string>? names)
    {
        var tracks = new List<AnimationTrack>(decoded.Bones);
        for (var bone = 0; bone < decoded.Bones; bone++)
        {
            var samples = new AnimationSample[decoded.Frames];
            for (var frame = 0; frame < decoded.Frames; frame++)
            {
                var rotation = decoded.Rotations[frame][bone];
                var translation = decoded.Translations[frame][bone];
                samples[frame] = new AnimationSample(translation, rotation);
            }

            tracks.Add(new AnimationTrack(bone, $"bone_{bone}", samples));
        }

        return new AnimationClip(
            Names.DisplayHash(decoded.Hash, names),
            decoded.Frames,
            profile.InferredFramesPerSecond,
            true,
            decoded.Bones > 0,
            tracks,
            decoded.SkinReference);
    }

    private readonly record struct RefItem(uint Hash, int Address);

    private readonly record struct HashList(int Count, int Data);

    private static HashList HashArray(Bin bin, int field)
    {
        var count = bin.I16(field);
        return new HashList(Math.Max(0, (int)count), field + 4 + bin.I32(field + 4));
    }

    private static List<RefItem> Refs(Bin bin, int field, int stride)
    {
        var list = HashArray(bin, field);
        var items = new List<RefItem>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            var at = list.Data + i * stride;
            items.Add(new RefItem(bin.U32(at), (int)bin.U32(at + 8)));
        }

        return items;
    }
}
