using System.Runtime.CompilerServices;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Diablo3;

public sealed class Diablo3Plugin : IAssetPlugin
{
    public PluginInfo Info { get; } = new(
        "elitelevel.diablo3",
        "Diablo III (console)",
        "0.2.0",
        "0.1",
        "Elite Level Software",
        "MIT",
        "Diablo III",
        "Blizzard (D3)",
        true,
        ["ps3", "xbox360", "switch", "ps4", "xboxone", "folder"],
        ["containers", "models", "textures"]);

    public ValueTask<IAssetSource> OpenAsync(IVirtualFileSystem vfs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IAssetSource>(Diablo3Source.Open(vfs));
    }
}

public sealed class Diablo3Source : IAssetSource, IContainerReader, IModelReader, ITextureReader, IMaterialTextureReader
{
    private const int TextureGroup = 44;
    private readonly Dictionary<string, ConsolePlatform> _platforms = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int[]> _modelTextures = new(StringComparer.Ordinal);
    private readonly object _textureIndexLock = new();
    private Dictionary<(int Sno, ConsolePlatform Platform), AssetEntry>? _textureBySno;
    private readonly List<AssetEntry> _entries = [];
    private readonly Dictionary<string, CpkArchive> _archives = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> _loose = new(StringComparer.Ordinal);

    private Diablo3Source()
    {
    }

    public static Diablo3Source Open(IVirtualFileSystem vfs)
    {
        var source = new Diablo3Source();
        foreach (var file in Walk(vfs.Root))
        {
            if (file.IsDirectory)
            {
                continue;
            }

            var path = file.FullPath.Replace('\\', '/').TrimStart('/');
            if (file.Name.EndsWith(".cpk", StringComparison.OrdinalIgnoreCase))
            {
                source.AddArchive(file, path);
                continue;
            }

            if (IsTocName(file.Name) || file.Name.Equals("Prefetch.dat", StringComparison.OrdinalIgnoreCase))
            {
                using var stream = file.OpenRead();
                var bytes = ReadAll(stream);
                var id = "file:" + path;
                source._loose[id] = bytes;
                var kind = AssetKind.Table;
                source._entries.Add(new AssetEntry(id, path, file.Name, kind, bytes.Length, null, Tags(file, "table")));
            }
        }

        return source;
    }

    public bool CanRead(AssetEntry entry) => entry.Kind == AssetKind.Container;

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
        if (entry.Id.StartsWith("member:", StringComparison.Ordinal))
        {
            var split = entry.Id.IndexOf('|');
            var archiveId = entry.Id[7..split];
            var name = entry.Id[(split + 1)..];
            if (!_archives.TryGetValue(archiveId, out var archive))
            {
                throw new FileNotFoundException("That container is not open.", entry.Path);
            }

            var member = archive.Find(name) ?? throw new FileNotFoundException("That member is not in the container.", name);
            return ValueTask.FromResult<Stream>(new MemoryStream(archive.Read(member), writable: false));
        }

        if (_loose.TryGetValue(entry.Id, out var bytes))
        {
            return ValueTask.FromResult<Stream>(new MemoryStream(bytes, writable: false));
        }

        if (_archives.TryGetValue(entry.Id, out var container))
        {
            return ValueTask.FromResult<Stream>(new MemoryStream(container.ReadContainerBytes(), writable: false));
        }

        throw new FileNotFoundException("That asset is not in this source.", entry.Path);
    }

    public ValueTask DisposeAsync()
    {
        foreach (var archive in _archives.Values)
        {
            archive.Dispose();
        }

        _archives.Clear();
        return ValueTask.CompletedTask;
    }

    private void AddArchive(IVirtualFile file, string path)
    {
        CpkArchive archive;
        try
        {
            archive = CpkArchive.Open(file.OpenRead());
        }
        catch (RawCutsceneException)
        {
            _entries.Add(new AssetEntry("file:" + path, path, file.Name, AssetKind.Container, file.Size, null, Tags(file, "raw-cutscene")));
            return;
        }
        catch (InvalidDataException ex)
        {
            _entries.Add(new AssetEntry("file:" + path, path, file.Name, AssetKind.Container, file.Size, null, Tags(file, "unreadable", ex.Message)));
            return;
        }

        var id = "cpk:" + path;
        _archives[id] = archive;
        var platform = ConsolePlatforms.FromCpk(archive.Header);
        _platforms[id] = platform;
        var version = $"v{archive.Header.Version}-{(archive.Header.BigEndian ? "be" : "le")}";
        var console = ConsolePlatforms.Tag(platform);
        _entries.Add(new AssetEntry(id, path, file.Name, AssetKind.Container, file.Size, null, Tags(file, version, "cpk", console)));
        foreach (var member in archive.Entries)
        {
            var memberPath = path + "/" + member.Name.Replace('\\', '/');
            var memberId = "member:" + id + "|" + member.Name;
            var extension = Extension(member.Name);
            _entries.Add(new AssetEntry(
                memberId,
                memberPath,
                Path.GetFileName(member.Name.Replace('\\', '/')),
                KindOf(extension),
                member.Size,
                path,
                [version, extension, console]));
        }
    }

    public bool CanReadModel(AssetEntry entry) => entry.Kind == AssetKind.Model && entry.Id.StartsWith("member:", StringComparison.Ordinal);

    public async ValueTask<ModelAsset> ReadModelAsync(AssetEntry entry, CancellationToken cancellationToken)
    {
        var bytes = await ReadMemberAsync(entry, cancellationToken).ConfigureAwait(false);
        var model = D3Appearance.Read(bytes, entry.Name);
        lock (_modelTextures)
        {
            _modelTextures[entry.Id] = model.TextureSnos;
        }

        return model.Model;
    }

    public bool CanReadTexture(AssetEntry entry) => entry.Kind == AssetKind.Texture && entry.Id.StartsWith("member:", StringComparison.Ordinal);

    public async ValueTask<TextureAsset> ReadTextureAsync(AssetEntry entry, CancellationToken cancellationToken)
    {
        var bytes = await ReadMemberAsync(entry, cancellationToken).ConfigureAwait(false);
        return D3Texture.Read(bytes, PlatformOf(entry), entry.Name);
    }

    public async ValueTask<TextureAsset?> ReadMaterialTextureAsync(AssetEntry model, int textureIndex, CancellationToken cancellationToken)
    {
        int[]? snos;
        lock (_modelTextures)
        {
            _modelTextures.TryGetValue(model.Id, out snos);
        }

        if (snos is null)
        {
            await ReadModelAsync(model, cancellationToken).ConfigureAwait(false);
            lock (_modelTextures)
            {
                snos = _modelTextures[model.Id];
            }
        }

        if (textureIndex < 0 || textureIndex >= snos.Length)
        {
            return null;
        }

        var texture = FindTexture(snos[textureIndex], PlatformOf(model));
        if (texture is null)
        {
            return null;
        }

        try
        {
            return await ReadTextureAsync(texture, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The texture for an SNO id, by name from the TOC files: the largest copy on the model's console.</summary>
    public AssetEntry? FindTexture(int sno, ConsolePlatform platform)
    {
        lock (_textureIndexLock)
        {
            _textureBySno ??= BuildTextureIndex();
        }

        return _textureBySno.TryGetValue((sno, platform), out var entry)
            ? entry
            : _textureBySno.GetValueOrDefault((sno, ConsolePlatform.Unknown));
    }

    private Dictionary<(int Sno, ConsolePlatform Platform), AssetEntry> BuildTextureIndex()
    {
        var names = new Dictionary<int, string>();
        foreach (var toc in _entries.Where(entry => IsTocName(entry.Name)))
        {
            try
            {
                var bytes = ReadMemberAsync(toc, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                foreach (var row in CoreToc.Parse(bytes).Where(row => row.GroupId == TextureGroup))
                {
                    names.TryAdd(row.SnoId, row.Name);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
            {
                // A TOC this version cannot read leaves its textures unnamed.
            }
        }

        var byName = new Dictionary<string, List<AssetEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _entries.Where(entry => entry.Kind == AssetKind.Texture))
        {
            var key = Path.GetFileNameWithoutExtension(entry.Name);
            if (!byName.TryGetValue(key, out var list))
            {
                byName[key] = list = [];
            }

            list.Add(entry);
        }

        var index = new Dictionary<(int Sno, ConsolePlatform Platform), AssetEntry>();
        foreach (var (sno, name) in names)
        {
            if (!byName.TryGetValue(name, out var copies))
            {
                continue;
            }

            foreach (var group in copies.GroupBy(PlatformOf))
            {
                var best = group.MaxBy(entry => entry.Size)!;
                index[(sno, group.Key)] = best;
                index.TryAdd((sno, ConsolePlatform.Unknown), best);
            }
        }

        return index;
    }

    private ConsolePlatform PlatformOf(AssetEntry entry)
    {
        if (!entry.Id.StartsWith("member:", StringComparison.Ordinal))
        {
            return ConsolePlatform.Unknown;
        }

        var archiveId = entry.Id[7..entry.Id.IndexOf('|')];
        return _platforms.GetValueOrDefault(archiveId);
    }

    private async ValueTask<byte[]> ReadMemberAsync(AssetEntry entry, CancellationToken cancellationToken)
    {
        await using var stream = await OpenRawAsync(entry, cancellationToken).ConfigureAwait(false);
        return ReadAll(stream);
    }

    private static AssetKind KindOf(string extension) => extension switch
    {
        "app" => AssetKind.Model,
        "tex" => AssetKind.Texture,
        _ => AssetKind.Raw
    };

    private static bool IsTocName(string name) =>
        name.Equals("CoreTOC.dat", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("TOC.dat", StringComparison.OrdinalIgnoreCase);

    private static string Extension(string name)
    {
        var cut = name.Split('|', 2)[0];
        var dot = cut.LastIndexOf('.');
        return dot < 0 ? "" : cut[(dot + 1)..].ToLowerInvariant();
    }

    private static string[] Tags(IVirtualFile file, params string[] extra)
    {
        var tags = new List<string>(extra.Where(tag => !string.IsNullOrEmpty(tag)));
        if (file.IsProtected)
        {
            tags.Add("protected");
        }

        return tags.ToArray();
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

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
