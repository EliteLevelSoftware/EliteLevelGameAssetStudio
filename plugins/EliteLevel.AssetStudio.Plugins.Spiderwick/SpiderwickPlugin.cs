using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

public sealed class SpiderwickPlugin : IAssetPlugin
{
    public PluginInfo Info { get; } = new(
        "elitelevel.spiderwick",
        "The Spiderwick Chronicles (PS2)",
        "0.2.0",
        "0.1",
        "Elite Level Software",
        "MIT",
        "The Spiderwick Chronicles",
        "Stormfront Ogre",
        true,
        ["ps2", "folder"],
        ["containers", "models", "textures", "animations", "maps"]);

    public ValueTask<IAssetSource> OpenAsync(IVirtualFileSystem vfs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IAssetSource>(SpiderwickSource.Open(vfs, cancellationToken));
    }
}

/// <summary>
/// Lists every file on the disc. .ZWD archives open as containers of hashed assets; .PSW
/// levels open as a level model plus their embedded textures. The AMAP tables are read when
/// the disc opens, so assets they name get their real names and each NM40 character mesh is
/// linked to its aniz skeleton and its textures, and each adat clip to the skeleton it moves.
/// </summary>
public sealed class SpiderwickSource : IAssetSource, IContainerReader, IModelReader, ITextureReader, IMaterialTextureReader, IAnimationReader, IClipMatcher
{
    private const int CacheSize = 4;
    private readonly List<AssetEntry> _entries = [];
    private readonly Dictionary<string, IVirtualFile> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Container, AwadEntry Entry)> _members = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Container, int Offset)> _worldTextures = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, byte[] Bytes)> _cache = new();
    private readonly Dictionary<uint, List<string>> _byHash = [];
    private readonly Dictionary<uint, string> _names = [];
    private readonly Dictionary<uint, AmapObject> _objects = [];
    private readonly Dictionary<string, (int Bones, string[] Clips)> _anizInfo = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, CharacterLink> _characters = [];
    private readonly Dictionary<uint, string> _adatNames = [];
    private readonly Dictionary<string, string> _adatRig = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _meshRig = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _meshBones = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, AnizRig> _rigs = new(StringComparer.Ordinal);
    private readonly object _cacheLock = new();

    private SpiderwickSource()
    {
    }

    public static SpiderwickSource Open(IVirtualFileSystem vfs, CancellationToken cancellationToken = default)
    {
        var source = new SpiderwickSource();
        foreach (var file in Walk(vfs.Root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file.IsDirectory)
            {
                continue;
            }

            var path = file.FullPath.Replace('\\', '/').TrimStart('/');
            var extension = Path.GetExtension(file.Name).TrimStart('.').ToLowerInvariant();
            try
            {
                switch (extension)
                {
                    case "zwd":
                        source.AddArchive(file, path);
                        continue;
                    case "psw":
                        source.AddWorld(file, path);
                        continue;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException)
            {
                source._files["file:" + path] = file;
                source._entries.Add(new AssetEntry("file:" + path, path, file.Name, AssetKind.Container, file.Size, null, ["unreadable", ex.Message]));
                continue;
            }

            var id = "file:" + path;
            source._files[id] = file;
            source._entries.Add(new AssetEntry(id, path, file.Name, LooseKind(extension), file.Size, null, ["ps2", extension]));
        }

        source.Link();
        return source;
    }

    /// <summary>Characters and clips found when the disc opened. Used by tests and the CLI notes.</summary>
    public int LinkedCharacters => _meshRig.Count;

    public int LinkedClips => _adatRig.Count;

    public bool CanRead(AssetEntry entry) => entry.Kind == AssetKind.Container && (entry.Id.StartsWith("zwd:", StringComparison.Ordinal) || entry.Id.StartsWith("psw:", StringComparison.Ordinal));

    public async IAsyncEnumerable<AssetEntry> ListAsync(AssetEntry container, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var entry in _entries.Where(item => item.ContainerPath == container.Path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return entry;
        }

        await Task.CompletedTask;
    }

    public async IAsyncEnumerable<AssetEntry> EnumerateAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var entry in _entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return entry;
        }

        await Task.CompletedTask;
    }

    public ValueTask<Stream> OpenRawAsync(AssetEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_members.TryGetValue(entry.Id, out var member))
        {
            var archive = Load(member.Container);
            return ValueTask.FromResult<Stream>(new MemoryStream(archive, member.Entry.Offset, member.Entry.Size, writable: false));
        }

        if (_worldTextures.TryGetValue(entry.Id, out var texture))
        {
            var world = Load(texture.Container);
            var size = PbTexture.TotalSize(world.AsSpan(texture.Offset));
            return ValueTask.FromResult<Stream>(new MemoryStream(world, texture.Offset, Math.Min(size, world.Length - texture.Offset), writable: false));
        }

        if (entry.Id.EndsWith("#level", StringComparison.Ordinal))
        {
            return ValueTask.FromResult<Stream>(new MemoryStream(Load(entry.ContainerPath!), writable: false));
        }

        if (entry.Id.StartsWith("zwd:", StringComparison.Ordinal) || entry.Id.StartsWith("psw:", StringComparison.Ordinal))
        {
            // Containers export decompressed, which is what every other tool wants.
            return ValueTask.FromResult<Stream>(new MemoryStream(Load(entry.Path), writable: false));
        }

        if (_files.TryGetValue(entry.Id, out var file))
        {
            return ValueTask.FromResult(file.OpenRead());
        }

        throw new FileNotFoundException("That asset is not in this source.", entry.Path);
    }

    public bool CanReadModel(AssetEntry entry) =>
        entry.Kind == AssetKind.Model && (_members.ContainsKey(entry.Id) || entry.Id.EndsWith("#level", StringComparison.Ordinal));

    public ValueTask<ModelAsset> ReadModelAsync(AssetEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (entry.Id.EndsWith("#level", StringComparison.Ordinal))
        {
            return ValueTask.FromResult(Axes.ToYUp(PswWorld.ReadLevel(Load(entry.ContainerPath!), entry.Name)));
        }

        var bytes = MemberBytes(entry);
        if (Nm40Model.IsMesh(bytes))
        {
            return ValueTask.FromResult(Axes.ToYUp(ReadCharacter(entry, bytes)));
        }

        return ValueTask.FromResult(Axes.ToYUp(PspbModel.Read(bytes, entry.Name).Model));
    }

    public bool CanReadTexture(AssetEntry entry) =>
        entry.Kind == AssetKind.Texture && (_members.ContainsKey(entry.Id) || _worldTextures.ContainsKey(entry.Id));

    public ValueTask<TextureAsset> ReadTextureAsync(AssetEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_worldTextures.TryGetValue(entry.Id, out var texture))
        {
            return ValueTask.FromResult(PbTexture.Read(Load(texture.Container).AsSpan(texture.Offset), entry.Name));
        }

        return ValueTask.FromResult(PbTexture.Read(MemberBytes(entry), entry.Name));
    }

    public ValueTask<TextureAsset?> ReadMaterialTextureAsync(AssetEntry model, int textureIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_members.TryGetValue(model.Id, out var owner))
        {
            return ValueTask.FromResult<TextureAsset?>(null);
        }

        if (owner.Entry.TypeHash == AssetTypes.Character)
        {
            return ValueTask.FromResult(CharacterTexture(owner, textureIndex));
        }

        if (textureIndex != 0)
        {
            return ValueTask.FromResult<TextureAsset?>(null);
        }

        var bytes = MemberBytes(model);
        var offset = PspbModel.FindTexture(bytes);
        if (offset is null)
        {
            return ValueTask.FromResult<TextureAsset?>(null);
        }

        try
        {
            var decoded = PbTexture.Read(bytes.AsSpan(offset.Value), model.Name + " texture");
            return ValueTask.FromResult<TextureAsset?>(decoded.Decoded ? decoded : null);
        }
        catch (InvalidDataException)
        {
            return ValueTask.FromResult<TextureAsset?>(null);
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_cacheLock)
        {
            _cache.Clear();
        }

        return ValueTask.CompletedTask;
    }

    private void AddArchive(IVirtualFile file, string path)
    {
        using var stream = file.OpenRead();
        var head = ZlibWrapper.InflatePrefix(stream, 12, out var total);
        var count = AwadArchive.ReadCount(head);
        stream.Position = 0;
        var toc = ZlibWrapper.InflatePrefix(stream, AwadArchive.TocSize(count), out _);
        var entries = AwadArchive.ReadEntries(toc, total);
        _files["zwd:" + path] = file;
        _entries.Add(new AssetEntry("zwd:" + path, path, file.Name, AssetKind.Container, total, null, ["ps2", "zwd", $"{entries.Count} assets"]));
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var (extension, kind, label) = AssetTypes.Describe(entry.TypeHash);
            var name = $"{entry.NameHash:x8}.{extension}";
            if (!used.Add(name))
            {
                name = $"{entry.NameHash:x8}-{i}.{extension}";
                used.Add(name);
            }

            var id = $"awad:{path}|{i}";
            _members[id] = (path, entry);
            if (!_byHash.TryGetValue(entry.NameHash, out var same))
            {
                same = [];
                _byHash[entry.NameHash] = same;
            }

            same.Add(id);
            _entries.Add(new AssetEntry(id, path + "/" + name, name, kind, entry.Size, path, ["ps2", label, $"type {entry.TypeHash:x8}"]));
        }

        if (!entries.Any(entry => entry.TypeHash is AssetTypes.Amap or AssetTypes.Aniz or AssetTypes.Character))
        {
            return;
        }

        // Names and links live in the AMAP; clip names live in each aniz. Both need the whole archive.
        var bytes = Load(path);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Offset + entry.Size > bytes.Length)
            {
                continue;
            }

            var data = bytes.AsSpan(entry.Offset, entry.Size);
            try
            {
                if (entry.TypeHash == AssetTypes.Amap && AmapFile.IsAmap(data))
                {
                    var (names, objects) = AmapFile.Read(data);
                    foreach (var (hash, text) in names)
                    {
                        _names.TryAdd(hash, text);
                    }

                    foreach (var (hash, item) in objects)
                    {
                        _objects.TryAdd(hash, item);
                    }
                }
                else if (entry.TypeHash == AssetTypes.Aniz && AnizSkeleton.IsAniz(data))
                {
                    _anizInfo[$"awad:{path}|{i}"] = (AnizSkeleton.BoneCount(data), AnizSkeleton.ClipNames(data));
                }
                else if (entry.TypeHash == AssetTypes.Character && Nm40Model.IsMesh(data))
                {
                    _meshBones[$"awad:{path}|{i}"] = Nm40Model.SkinBones(data).DefaultIfEmpty(-1).Max() + 1;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException)
            {
                // A table that does not parse leaves its assets with hash names.
            }
        }
    }

    private sealed record CharacterLink(string Name, uint Mesh, uint? Anim, uint? Texture, uint? HeadTexture);

    /// <summary>Joins meshes, skeletons, clips and textures through the AMAP records, then names what it can.</summary>
    private void Link()
    {
        var keyByName = _names.GroupBy(pair => pair.Value, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First().Key, StringComparer.Ordinal);
        var headKey = keyByName.GetValueOrDefault("headtexture");
        var clipByName = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var (hash, item) in _objects)
        {
            var name = _names.GetValueOrDefault(hash);
            if (item.Type == AmapFile.CharacterType && item.Get(AmapFile.MeshKey) is { } mesh)
            {
                _characters.TryAdd(mesh, new CharacterLink(
                    name ?? $"{mesh:x8}", mesh, item.Get(AmapFile.AnimKey), item.Get(AmapFile.TextureKey),
                    headKey != 0 ? item.Get(headKey) : null));
            }
            else if (item.Type == AmapFile.AnimationType && name is not null && item.Get(AmapFile.AnimKey) is { } adat)
            {
                clipByName.TryAdd(name, adat);
                _adatNames.TryAdd(adat, name);
            }
        }

        foreach (var (anizId, info) in _anizInfo)
        {
            var container = _members[anizId].Container;
            foreach (var clip in info.Clips)
            {
                if (clipByName.TryGetValue(clip, out var adat) && Member(adat, AssetTypes.Adat, container) is { } adatId
                    && _members[adatId].Container == container)
                {
                    _adatRig.TryAdd(adatId, anizId);
                }
            }
        }

        foreach (var (id, (container, entry)) in _members)
        {
            if (entry.TypeHash != AssetTypes.Character)
            {
                continue;
            }

            if (_characters.TryGetValue(entry.NameHash, out var link) && link.Anim is { } anim
                && Member(anim, AssetTypes.Aniz, container) is { } anizId)
            {
                _meshRig[id] = anizId;
                continue;
            }

        }

        // Meshes with no AMAP record (held items such as the slingshot and the butterfly net):
        // the unclaimed skeleton in the same archive whose bone count fits the skin most tightly.
        var claimed = _meshRig.Values.ToHashSet(StringComparer.Ordinal);
        foreach (var (id, (container, entry)) in _members.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (entry.TypeHash != AssetTypes.Character || _meshRig.ContainsKey(id))
            {
                continue;
            }

            var needed = _meshBones.GetValueOrDefault(id);
            var best = _anizInfo
                .Where(pair => _members[pair.Key].Container == container && !claimed.Contains(pair.Key) && pair.Value.Bones >= needed)
                .OrderBy(pair => pair.Value.Bones)
                .Select(pair => pair.Key)
                .FirstOrDefault();
            if (best is not null)
            {
                _meshRig[id] = best;
                claimed.Add(best);
            }
        }

        var taken = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var renames = new Dictionary<int, string>();
        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (entry.ContainerPath is null || !_members.TryGetValue(entry.Id, out var member) || NameFor(member.Entry) is not { } name)
            {
                continue;
            }

            renames[i] = Sanitize(name);
        }

        for (var i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];
            if (entry.ContainerPath is null)
            {
                continue;
            }

            if (!taken.TryGetValue(entry.ContainerPath, out var names))
            {
                names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                taken[entry.ContainerPath] = names;
            }

            if (!renames.TryGetValue(i, out var stem))
            {
                names.Add(entry.Name);
                continue;
            }

            var extension = Path.GetExtension(entry.Name);
            var renamed = stem + extension;
            if (!names.Add(renamed))
            {
                renamed = $"{stem}-{_members[entry.Id].Entry.NameHash:x8}{extension}";
                names.Add(renamed);
            }

            _entries[i] = entry with { Name = renamed, Path = entry.ContainerPath + "/" + renamed };
        }
    }

    private string? NameFor(AwadEntry entry)
    {
        if (entry.TypeHash == AssetTypes.Character && _characters.TryGetValue(entry.NameHash, out var character))
        {
            return character.Name;
        }

        if (entry.TypeHash == AssetTypes.Aniz)
        {
            var owner = _characters.Values.FirstOrDefault(link => link.Anim == entry.NameHash);
            if (owner is not null)
            {
                return owner.Name;
            }
        }

        if (entry.TypeHash is AssetTypes.Aniz or AssetTypes.Character && RigName(entry) is { } rigName)
        {
            return rigName;
        }

        if (entry.TypeHash == AssetTypes.Adat && _adatNames.TryGetValue(entry.NameHash, out var clip))
        {
            return clip;
        }

        return _names.GetValueOrDefault(entry.NameHash);
    }

    /// <summary>For a skeleton (or a mesh linked to one) with no AMAP name: the prefix its clip names share, such as "SlingShot".</summary>
    private string? RigName(AwadEntry entry)
    {
        var anizId = _anizInfo.Keys.FirstOrDefault(key => _members[key].Entry == entry)
            ?? _meshRig.FirstOrDefault(pair => _members[pair.Key].Entry == entry).Value;
        if (anizId is null || !_anizInfo.TryGetValue(anizId, out var info) || info.Clips.Length == 0)
        {
            return null;
        }

        var prefixes = info.Clips.Select(clip => clip.Split('_')[0]).Distinct(StringComparer.Ordinal).ToList();
        return prefixes.Count == 1 && prefixes[0].Length > 0 ? prefixes[0] : null;
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) || c is '/' or '\\' or ':' ? '_' : c).ToArray();
        var text = new string(chars).Trim();
        return text.Length == 0 ? "_" : text;
    }

    /// <summary>The member with that hash and type, in the given archive first.</summary>
    private string? Member(uint hash, uint type, string? container)
    {
        if (!_byHash.TryGetValue(hash, out var ids))
        {
            return null;
        }

        string? fallback = null;
        foreach (var id in ids)
        {
            var member = _members[id];
            if (member.Entry.TypeHash != type)
            {
                continue;
            }

            if (member.Container == container)
            {
                return id;
            }

            fallback ??= id;
        }

        return fallback;
    }

    private AnizRig? Rig(string? anizId)
    {
        if (anizId is null)
        {
            return null;
        }

        return _rigs.GetOrAdd(anizId, id => AnizSkeleton.Read(MemberBytes(_members[id].Container, _members[id].Entry)));
    }

    private uint? SlotTexture(AwadEntry mesh, int slot)
    {
        if (!_characters.TryGetValue(mesh.NameHash, out var link))
        {
            return null;
        }

        return slot == 1 ? link.HeadTexture ?? link.Texture : link.Texture;
    }

    private ModelAsset ReadCharacter(AssetEntry entry, byte[] bytes)
    {
        var member = _members[entry.Id];
        var sizes = new Dictionary<int, (int Width, int Height)?>();
        (int Width, int Height)? Size(int slot)
        {
            if (!sizes.TryGetValue(slot, out var size))
            {
                size = null;
                if (SlotTexture(member.Entry, slot) is { } hash && Member(hash, AssetTypes.Texture, member.Container) is { } textureId)
                {
                    var texture = _members[textureId];
                    var head = Load(texture.Container).AsSpan(texture.Entry.Offset, Math.Min(texture.Entry.Size, PbTexture.HeaderSize));
                    if (PbTexture.IsTexture(head))
                    {
                        var (w, h, _, _) = PbTexture.ReadHeader(head);
                        size = (w, h);
                    }
                }

                sizes[slot] = size;
            }

            return size;
        }

        var mesh = Nm40Model.Read(bytes);
        AnizRig? rig = null;
        string? rigNote = null;
        try
        {
            rig = Rig(_meshRig.GetValueOrDefault(entry.Id));
            if (rig is not null && mesh.HighestBone >= rig.BoneCount)
            {
                rigNote = $"its skeleton has {rig.BoneCount} bones but the skin uses bone {mesh.HighestBone}";
                rig = null;
            }
        }
        catch (InvalidDataException ex)
        {
            rigNote = ex.Message;
        }

        var slots = mesh.SurfaceSlots.DefaultIfEmpty(0).Max() + 1;
        var materials = new MaterialSlot[slots];
        for (var s = 0; s < slots; s++)
        {
            var found = Size(s) is not null;
            materials[s] = new MaterialSlot(s == 1 ? "headtexture" : s == 0 ? "texture" : $"texture {s}", found ? s : null, BlendMode.Opaque, 1f, found ? null : "No texture is linked to this slot.");
        }

        var notes = new List<string> { "PS2", $"{mesh.Chains} parts", $"{mesh.Batches} VIF batches", $"{mesh.Triangles} triangles" };
        notes.Add(rig is null ? "no skeleton" + (rigNote is null ? "" : $" ({rigNote})") : $"{rig.BoneCount} bones, {rig.ClipNames.Length} clips");
        return new ModelAsset(entry.Name, mesh.Vertices, mesh.Surfaces, materials, rig?.ToSkeleton(), rig is null ? null : mesh.Skin, string.Join(", ", notes));
    }

    private TextureAsset? CharacterTexture((string Container, AwadEntry Entry) owner, int slot)
    {
        if (SlotTexture(owner.Entry, slot) is not { } hash || Member(hash, AssetTypes.Texture, owner.Container) is not { } id)
        {
            return null;
        }

        try
        {
            var texture = _members[id];
            var decoded = PbTexture.Read(MemberBytes(texture.Container, texture.Entry), _names.GetValueOrDefault(hash) ?? $"{hash:x8}");
            return decoded.Decoded ? decoded : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    public bool CanReadAnimation(AssetEntry entry) =>
        entry.Kind == AssetKind.Animation && _members.TryGetValue(entry.Id, out var member) && member.Entry.TypeHash == AssetTypes.Adat;

    public ValueTask<IReadOnlyList<AnimationClip>> ReadAnimationsAsync(AssetEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanReadAnimation(entry))
        {
            return ValueTask.FromResult<IReadOnlyList<AnimationClip>>([]);
        }

        var member = _members[entry.Id];
        var bytes = MemberBytes(entry);
        if (!AdatClip.IsAdat(bytes))
        {
            return ValueTask.FromResult<IReadOnlyList<AnimationClip>>([]);
        }

        var anizId = _adatRig.GetValueOrDefault(entry.Id);
        if (anizId is null)
        {
            // Not named by any AMAP: a skeleton in the same archive with the same bone count.
            var bones = AdatClip.BoneCount(bytes);
            anizId = _anizInfo.Where(pair => _members[pair.Key].Container == member.Container && pair.Value.Bones == bones)
                .Select(pair => pair.Key).FirstOrDefault();
        }

        var rig = Rig(anizId);
        if (rig is null)
        {
            return ValueTask.FromResult<IReadOnlyList<AnimationClip>>([]);
        }

        var clip = AdatClip.Read(bytes, Path.GetFileNameWithoutExtension(entry.Name), rig, _members[anizId!].Entry.NameHash);
        return ValueTask.FromResult<IReadOnlyList<AnimationClip>>([Axes.ToYUp(clip)]);
    }

    /// <summary>A character plays the clips its own skeleton names, not every clip with the same bone count.</summary>
    public async ValueTask<IReadOnlyList<MatchedClip>?> FindClipsForModelAsync(AssetEntry model, CancellationToken cancellationToken)
    {
        if (!_meshRig.TryGetValue(model.Id, out var anizId))
        {
            return null;
        }

        var entries = EntriesById();
        var found = new List<MatchedClip>();
        foreach (var (adatId, rig) in _adatRig)
        {
            if (rig != anizId || !entries.TryGetValue(adatId, out var entry))
            {
                continue;
            }

            foreach (var clip in await ReadAnimationsAsync(entry, cancellationToken).ConfigureAwait(false))
            {
                found.Add(new MatchedClip(entry, clip, true));
            }
        }

        return found.Count > 0 ? found : null;
    }

    /// <summary>A clip is worn by a character mesh linked to the skeleton the clip belongs to.</summary>
    public ValueTask<ClipWearer?> FindModelForClipAsync(AssetEntry clip, CancellationToken cancellationToken)
    {
        if (!_adatRig.TryGetValue(clip.Id, out var anizId))
        {
            return ValueTask.FromResult<ClipWearer?>(null);
        }

        var container = _members[clip.Id].Container;
        var meshId = _meshRig
            .Where(pair => pair.Value == anizId)
            .Select(pair => pair.Key)
            .OrderBy(id => _members[id].Container == container ? 0 : 1)
            .ThenBy(id => id, StringComparer.Ordinal)
            .FirstOrDefault();
        var entries = EntriesById();
        return ValueTask.FromResult<ClipWearer?>(meshId is not null && entries.TryGetValue(meshId, out var mesh) ? new ClipWearer(mesh) : null);
    }

    private Dictionary<string, AssetEntry>? _entriesById;

    private Dictionary<string, AssetEntry> EntriesById() =>
        _entriesById ??= _entries.GroupBy(entry => entry.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);

    private void AddWorld(IVirtualFile file, string path)
    {
        _files["psw:" + path] = file;
        var bytes = Load(path);
        if (!PswWorld.IsWorld(bytes))
        {
            throw new InvalidDataException("The level does not start with PSWB.");
        }

        _entries.Add(new AssetEntry("psw:" + path, path, file.Name, AssetKind.Container, bytes.Length, null, ["ps2", "psw", "level"]));
        var stem = Path.GetFileNameWithoutExtension(file.Name).ToLowerInvariant();
        _entries.Add(new AssetEntry($"psw:{path}#level", $"{path}/{stem}.level", $"{stem}.level", AssetKind.Model, bytes.Length, path, ["ps2", "level geometry"]));
        foreach (var offset in PswWorld.FindTextures(bytes))
        {
            var name = $"{stem}_{offset:x6}.pb";
            var id = $"psw:{path}#tex{offset:x}";
            _worldTextures[id] = (path, offset);
            _entries.Add(new AssetEntry(id, $"{path}/{name}", name, AssetKind.Texture, PbTexture.TotalSize(bytes.AsSpan(offset)), path, ["ps2", "level texture"]));
        }
    }

    private byte[] MemberBytes(AssetEntry entry)
    {
        if (!_members.TryGetValue(entry.Id, out var member))
        {
            throw new FileNotFoundException("That asset is not in this source.", entry.Path);
        }

        return Load(member.Container).AsSpan(member.Entry.Offset, member.Entry.Size).ToArray();
    }

    private byte[] MemberBytes(string container, AwadEntry entry) =>
        Load(container).AsSpan(entry.Offset, entry.Size).ToArray();

    /// <summary>The decompressed archive or level, kept for the last few files opened.</summary>
    private byte[] Load(string path)
    {
        lock (_cacheLock)
        {
            for (var node = _cache.First; node is not null; node = node.Next)
            {
                if (node.Value.Key == path)
                {
                    _cache.Remove(node);
                    _cache.AddFirst(node);
                    return node.Value.Bytes;
                }
            }
        }

        var file = _files.GetValueOrDefault("zwd:" + path) ?? _files.GetValueOrDefault("psw:" + path)
            ?? throw new FileNotFoundException("That container is not open.", path);
        byte[] bytes;
        using (var stream = file.OpenRead())
        {
            bytes = ZlibWrapper.Inflate(stream);
        }

        lock (_cacheLock)
        {
            _cache.AddFirst((path, bytes));
            while (_cache.Count > CacheSize)
            {
                _cache.RemoveLast();
            }
        }

        return bytes;
    }

    private static AssetKind LooseKind(string extension) => extension switch
    {
        "seg" or "bnk" => AssetKind.Audio,
        "sub" or "cnf" => AssetKind.Text,
        "bin" => AssetKind.Table,
        _ => AssetKind.Raw
    };

    private static IEnumerable<IVirtualFile> Walk(IVirtualFile node)
    {
        yield return node;
        if (!node.IsDirectory)
        {
            yield break;
        }

        foreach (var child in node.Children)
        {
            foreach (var nested in Walk(child))
            {
                yield return nested;
            }
        }
    }
}
