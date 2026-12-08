using System.Runtime.CompilerServices;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

public sealed class SpiderwickPlugin : IAssetPlugin
{
    public PluginInfo Info { get; } = new(
        "elitelevel.spiderwick",
        "The Spiderwick Chronicles (PS2)",
        "0.1.0",
        "0.1",
        "Elite Level Software",
        "MIT",
        "The Spiderwick Chronicles",
        "Stormfront Ogre",
        true,
        ["ps2", "folder"],
        ["containers", "models", "textures", "maps"]);

    public ValueTask<IAssetSource> OpenAsync(IVirtualFileSystem vfs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IAssetSource>(SpiderwickSource.Open(vfs, cancellationToken));
    }
}

/// <summary>
/// Lists every file on the disc. .ZWD archives open as containers of hashed assets; .PSW
/// levels open as a level model plus their embedded textures.
/// </summary>
public sealed class SpiderwickSource : IAssetSource, IContainerReader, IModelReader, ITextureReader, IMaterialTextureReader
{
    private const int CacheSize = 4;
    private readonly List<AssetEntry> _entries = [];
    private readonly Dictionary<string, IVirtualFile> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Container, AwadEntry Entry)> _members = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Container, int Offset)> _worldTextures = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, byte[] Bytes)> _cache = new();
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

        return source;
    }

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
            return ValueTask.FromResult(PswWorld.ReadLevel(Load(entry.ContainerPath!), entry.Name));
        }

        var bytes = MemberBytes(entry);
        return ValueTask.FromResult(PspbModel.Read(bytes, entry.Name).Model);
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
        if (textureIndex != 0 || !_members.ContainsKey(model.Id))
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
            _entries.Add(new AssetEntry(id, path + "/" + name, name, kind, entry.Size, path, ["ps2", label, $"type {entry.TypeHash:x8}"]));
        }
    }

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
