using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

/// <summary>Xbox 360 resource EDBs: listed when the source opens, decoded when an asset is viewed or exported.</summary>
public sealed partial class EurocomSource
{
    private const string LevelName = "level geometry";

    private readonly Dictionary<string, XenonFile> _xenonFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Owner, XenonResource Resource)> _xenonResources = new(StringComparer.Ordinal);

    private sealed record XenonFile(string Name, List<XenonResource> Resources, Dictionary<uint, int> TextureIndex, Func<int, int, byte[]> Read);

    /// <summary>
    /// Lists one EDB from its leading bytes (header and resource lists). Resource bytes are read through
    /// <paramref name="read"/> only when an asset is opened, so a whole disc never sits in memory.
    /// </summary>
    private void AddXenonEdb(string id, string path, string name, byte[] head, long length, Func<int, int, byte[]> read, string? container)
    {
        List<XenonResource> resources;
        try
        {
            resources = XenonEdb.ReadTable(head, length);
        }
        catch (Exception ex) when (IsDecodeFailure(ex))
        {
            _entries.Add(Entry(id, path, name, AssetKind.Container, length, container, ["edb", "x360", "unreadable", Describe(ex)]));
            return;
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        var textures = resources.Where(item => item.Kind == XenonEdb.TextureKind).ToList();
        var textureIndex = new Dictionary<uint, int>();
        for (var i = 0; i < textures.Count; i++)
        {
            textureIndex.TryAdd(textures[i].Hash, i);
        }

        _xenonFiles[id] = new XenonFile(stem, resources, textureIndex, read);
        _entries.Add(Entry(id, path, name, AssetKind.Container, length, container, ["edb", "x360", resources.Count + " resources"]));
        for (var i = 0; i < textures.Count; i++)
        {
            var textureId = id + "#texture" + i;
            var textureName = $"{stem} texture {textures[i].Hash:x8}";
            _xenonResources[textureId] = (id, textures[i]);
            _entries.Add(Entry(textureId, path + "/" + textureName, textureName, AssetKind.Texture, Math.Max(textures[i].DecodedSize, textures[i].StoredSize), path, ["x360", "texture"]));
        }

        var entities = resources.Where(item => item.Kind == XenonEdb.EntityKind).ToList();
        for (var i = 0; i < entities.Count; i++)
        {
            var modelId = id + "#model" + i;
            var modelName = $"{stem} entity {entities[i].Hash:x8}";
            _xenonResources[modelId] = (id, entities[i]);
            AddToIndex(_xenonModelsByHash, entities[i].Hash, modelId);
            _entries.Add(Entry(modelId, path + "/" + modelName, modelName, AssetKind.Model, Math.Max(entities[i].DecodedSize, entities[i].StoredSize), path, ["x360", "entity"]));
        }

        if (entities.Count > 1 && (stem.EndsWith("_geo", StringComparison.OrdinalIgnoreCase) || resources.Any(item => item.Kind == 0xCA)))
        {
            var levelId = id + "#level";
            _entries.Add(Entry(levelId, path + "/" + LevelName, stem + " " + LevelName, AssetKind.Model, entities.Sum(item => (long)item.DecodedSize), path,
                ["x360", "level", entities.Count + " entities"]));
        }

        foreach (var resource in resources.Where(item => item.Kind is not (XenonEdb.TextureKind or XenonEdb.EntityKind)))
        {
            var kind = XenonEdb.KindName(resource.Kind);
            var resourceId = id + "#res" + resource.List.ToString("x2") + "-" + resource.Index;
            var resourceName = $"{stem} {kind} {resource.Hash:x8}";
            _xenonResources[resourceId] = (id, resource);
            var size = Math.Max(resource.DecodedSize, resource.StoredSize);
            if (resource.Kind == XenonEdb.ClipKind)
            {
                var clip = Entry(resourceId, path + "/" + resourceName, resourceName, AssetKind.Animation, size, path, ["x360", kind, "skeletal"]);
                _xenonClips.Add(clip);
                _entries.Add(clip);
                continue;
            }

            if (resource.Kind == XenonEdb.SkinKind)
            {
                AddToIndex(_xenonSkinsByHash, resource.Hash, resourceId);
            }

            _entries.Add(Entry(resourceId, path + "/" + resourceName, resourceName, AssetKind.Raw, size, path,
                ["x360", kind, resource.Kind switch { XenonEdb.MaterialKind => "material", XenonEdb.SkinKind => "skeleton", _ => "not-decoded" }]));
        }
    }

    private bool IsXenonModel(string id) => id.EndsWith("#level", StringComparison.Ordinal) || (_xenonResources.TryGetValue(id, out var item) && item.Resource.Kind == XenonEdb.EntityKind);

    private bool IsXenonTexture(string id) => _xenonResources.TryGetValue(id, out var item) && item.Resource.Kind == XenonEdb.TextureKind;

    private byte[] LoadXenon(string owner, XenonResource resource)
    {
        var stored = _xenonFiles[owner].Read(resource.Offset, resource.StoredSize);
        return Edl.IsBlock(stored) ? Edl.Decode(stored) : stored;
    }

    private TextureAsset ReadXenonTexture(string id)
    {
        var (owner, resource) = _xenonResources[id];
        return XenonTexture.Read(LoadXenon(owner, resource), $"{_xenonFiles[owner].Name} texture {resource.Hash:x8}");
    }

    private ModelAsset ReadXenonModel(AssetEntry entry)
    {
        var owner = Owner(entry.Id);
        var file = _xenonFiles[owner];
        var materials = new List<MaterialSlot>();
        var materialSlots = new Dictionary<uint, int>();
        var vertices = new List<MeshVertex>();
        var surfaces = new List<MeshSurface>();
        var entities = entry.Id.EndsWith("#level", StringComparison.Ordinal)
            ? file.Resources.Where(item => item.Kind == XenonEdb.EntityKind).ToList()
            : [_xenonResources[entry.Id].Resource];
        var skipped = 0;
        var bones = 0;
        XenonMesh? single = null;
        foreach (var resource in entities)
        {
            XenonMesh mesh;
            try
            {
                mesh = XenonEntity.Read(LoadXenon(owner, resource));
            }
            catch (Exception ex) when (IsDecodeFailure(ex) && entities.Count > 1)
            {
                skipped++;
                continue;
            }

            bones = Math.Max(bones, mesh.BoneCount);
            single = entities.Count == 1 ? mesh : null;
            var first = vertices.Count;
            var normals = SmoothNormals(mesh.Positions, mesh.Indices);
            for (var i = 0; i < mesh.Positions.Length; i++)
            {
                vertices.Add(new MeshVertex(mesh.Positions[i], normals[i], mesh.Uvs[i], new Vec4(1, 1, 1, 1)));
            }

            for (var s = 0; s < mesh.Submeshes.Length; s++)
            {
                var submesh = mesh.Submeshes[s];
                if (!materialSlots.TryGetValue(submesh.Material, out var slot))
                {
                    slot = materials.Count;
                    materialSlots[submesh.Material] = slot;
                    var texture = DiffuseTexture(owner, file, submesh.Material);
                    materials.Add(new MaterialSlot(submesh.Material == 0 ? "untextured" : $"material {submesh.Material:x8}", texture, BlendMode.Opaque, 1f,
                        submesh.Material == 0 ? "This part has no material." : texture is null ? "Texture is not in this EDB." : null));
                }

                var indices = mesh.Indices.AsSpan(submesh.FirstIndex, submesh.Triangles * 3).ToArray();
                for (var i = 0; i < indices.Length; i++)
                {
                    indices[i] += first;
                }

                surfaces.Add(new MeshSurface(entities.Count > 1 ? $"{resource.Hash:x8} part {s}" : $"part {s}", indices, slot, false));
            }
        }

        if (vertices.Count == 0 && entities.Count == 1)
        {
            return new ModelAsset(entry.Name, [], [], [], null, null, "Xbox 360, empty entity (a locator with no geometry)");
        }

        if (vertices.Count == 0)
        {
            throw new InvalidDataException("No entity in this EDB decoded.");
        }

        var notes = new List<string> { "Xbox 360", "bind pose" };
        Skeleton? skeleton = null;
        VertexSkin[]? skin = null;
        if (single is { BoneCount: > 0 })
        {
            (skeleton, skin, var rigNote) = XenonRig(owner, entities[0].Hash, single, vertices);
            notes.Add(rigNote);
        }
        else if (bones > 0)
        {
            notes.Add($"{bones} bones not applied to level geometry");
        }

        if (single?.Note is { } meshNote)
        {
            notes.Add(meshNote);
        }

        if (skipped > 0)
        {
            notes.Add($"{skipped} of {entities.Count} entities skipped");
        }

        return new ModelAsset(entry.Name, vertices.ToArray(), surfaces.ToArray(), materials.ToArray(), skeleton, skin, string.Join(", ", notes));
    }

    /// <summary>A material lists its texture hashes in slot order; the first is the diffuse map.</summary>
    private int? DiffuseTexture(string owner, XenonFile file, uint material)
    {
        var resource = file.Resources.FirstOrDefault(item => item.Hash == material);
        if (resource is null)
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = LoadXenon(owner, resource);
        }
        catch (Exception ex) when (IsDecodeFailure(ex))
        {
            return null;
        }

        for (var at = 0x24; at + 4 <= bytes.Length; at += 4)
        {
            var value = XenonEdb.U32(bytes, at);
            if (value >> 24 == XenonEdb.TextureKind && file.TextureIndex.TryGetValue(value, out var index))
            {
                return index;
            }
        }

        return null;
    }

    private static Vec3[] SmoothNormals(Vec3[] positions, int[] indices)
    {
        var sums = new (float X, float Y, float Z)[positions.Length];
        for (var i = 0; i + 2 < indices.Length; i += 3)
        {
            var a = positions[indices[i]];
            var b = positions[indices[i + 1]];
            var c = positions[indices[i + 2]];
            float ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z;
            float vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
            var n = ((uy * vz) - (uz * vy), (uz * vx) - (ux * vz), (ux * vy) - (uy * vx));
            foreach (var index in (ReadOnlySpan<int>)[indices[i], indices[i + 1], indices[i + 2]])
            {
                sums[index] = (sums[index].X + n.Item1, sums[index].Y + n.Item2, sums[index].Z + n.Item3);
            }
        }

        var normals = new Vec3[positions.Length];
        for (var i = 0; i < sums.Length; i++)
        {
            var (x, y, z) = sums[i];
            var length = MathF.Sqrt((x * x) + (y * y) + (z * z));
            normals[i] = length > 0 ? new Vec3(x / length, y / length, z / length) : new Vec3(0, 1, 0);
        }

        return normals;
    }
}
