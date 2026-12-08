using System.Runtime.CompilerServices;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

public sealed class EurocomPlugin : IAssetPlugin
{
    public PluginInfo Info { get; } = new(
        "elitelevel.eurocom",
        "Eurocom (At World's End)",
        "0.1.0",
        "0.1",
        "Elite Level Software",
        "MIT",
        "Pirates of the Caribbean: At World's End",
        "Eurocom EngineX",
        true,
        ["pc", "xbox360", "folder"],
        ["containers", "models", "textures", "animations", "audio", "maps"]);

    public ValueTask<IAssetSource> OpenAsync(IVirtualFileSystem vfs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IAssetSource>(EurocomSource.Open(vfs));
    }
}

public sealed partial class EurocomSource : IAssetSource, IContainerReader, IModelReader, ITextureReader, IAnimationReader, IMapReader, IMaterialTextureReader, IExportConventions
{
    private readonly List<AssetEntry> _entries = [];
    private readonly Dictionary<string, byte[]> _bytes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModelAsset> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TextureAsset> _textures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AnimationClip> _clips = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MapAsset> _maps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (IVirtualFile File, long Offset, int Length)> _slices = new(StringComparer.Ordinal);

    private EurocomSource()
    {
    }

    /// <summary>Decoder notes per EDB id: skipped sections and items. Used by diagnostics.</summary>
    internal Dictionary<string, List<string>> EdbNotes { get; } = new(StringComparer.Ordinal);

    public static EurocomSource Open(IVirtualFileSystem vfs)
    {
        var source = new EurocomSource();
        var files = Flatten(vfs.Root).Where(file => !file.IsDirectory).ToList();
        var byPath = new Dictionary<string, IVirtualFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            byPath[Normalize(file.FullPath)] = file;
        }

        var profile = GameProfile.Awe;
        foreach (var file in files)
        {
            profile = GameProfile.FromExecutableName(file.Name);
            if (profile.Id == "ice-age-2")
            {
                break;
            }
        }

        var names = new Dictionary<uint, string>();
        var archives = new List<(IVirtualFile Bin, FileList List, string Path)>();
        foreach (var file in files)
        {
            if (!file.Name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var bytes = ReadAll(file);
            if (!FileList.LooksLike(bytes))
            {
                continue;
            }

            try
            {
                archives.Add((file, FileList.Read(bytes), Normalize(file.FullPath)));
            }
            catch (Exception ex) when (IsDecodeFailure(ex))
            {
                source._entries.Add(Entry("file:" + Normalize(file.FullPath), Normalize(file.FullPath), file.Name, AssetKind.Container, file.Size, null, ["unreadable"]));
            }
        }

        foreach (var archive in archives)
        {
            foreach (var item in archive.List.Files)
            {
                if (!item.Path.EndsWith(".h", StringComparison.OrdinalIgnoreCase) || item.Length > 5_000_000)
                {
                    continue;
                }

                if (!TrySlice(byPath, archive, item, out var file, out var offset))
                {
                    continue;
                }

                var text = System.Text.Encoding.ASCII.GetString(ReadSlice(file, offset, (int)item.Length));
                foreach (var pair in Names.ParseHashHeader(text))
                {
                    names[pair.Key] = pair.Value;
                }
            }
        }

        var consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var archive in archives)
        {
            var id = "filelist:" + archive.Path;
            consumed.Add(archive.Path);
            source._bytes[id] = ReadAll(archive.Bin);
            source._entries.Add(Entry(id, archive.Path, archive.Bin.Name, AssetKind.Container, archive.Bin.Size, null,
                ["filelist", "v" + archive.List.Version, "build-type-" + archive.List.BuildType]));
            foreach (var item in archive.List.Files)
            {
                var inner = Names.StripDrive(item.Path);
                var path = archive.Path + "/" + inner;
                var memberId = "member:" + id + "|" + inner;
                if (!TrySlice(byPath, archive, item, out var dataFile, out var offset))
                {
                    source._entries.Add(Entry(memberId, path, Path.GetFileName(inner), AssetKind.Raw, item.Length, archive.Path, ["missing-data"]));
                    continue;
                }

                var length = MemberLength(ReadSlice(dataFile, offset, (int)Math.Min(item.Length, 0x18u)), item.Length, dataFile.Size - offset);
                source._slices[memberId] = (dataFile, offset, length);
                if (length >= 0x100 && XenonEdb.IsXenonEdb(ReadSlice(dataFile, offset, 0x100)))
                {
                    // Xbox 360 EDBs: read the resource lists now and each resource when it is opened.
                    var head = ReadSlice(dataFile, offset, 0x100);
                    var table = ReadSlice(dataFile, offset, Math.Min(length, XenonEdb.TableExtent(head)));
                    var (memberFile, memberOffset) = (dataFile, offset);
                    source.AddXenonEdb(memberId, path, Path.GetFileName(inner), table, length,
                        (at, count) => ReadSlice(memberFile, memberOffset + at, count), archive.Path);
                    continue;
                }

                var payload = ReadSlice(dataFile, offset, length);
                source.AddFile(memberId, path, payload, archive.Path, profile, names);
            }
        }

        foreach (var file in files)
        {
            var path = Normalize(file.FullPath);
            if (!consumed.Add(path))
            {
                continue;
            }

            if (archives.Count > 0 && !file.Name.EndsWith(".edb", StringComparison.OrdinalIgnoreCase)
                && !file.Name.EndsWith(".sfx", StringComparison.OrdinalIgnoreCase)
                && !file.Name.EndsWith(".mjp", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var bytes = ReadAll(file);
            var id = "file:" + path;
            source._bytes[id] = bytes;
            source.AddFile(id, path, bytes, null, profile, names);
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
        if (_xenonResources.TryGetValue(entry.Id, out var resource))
        {
            return ValueTask.FromResult<Stream>(new MemoryStream(LoadXenon(resource.Owner, resource.Resource), writable: false));
        }

        if (_bytes.TryGetValue(entry.Id, out var bytes))
        {
            return ValueTask.FromResult<Stream>(new MemoryStream(bytes, writable: false));
        }

        if (_slices.TryGetValue(Owner(entry.Id), out var slice))
        {
            return ValueTask.FromResult<Stream>(new MemoryStream(ReadSlice(slice.File, slice.Offset, slice.Length), writable: false));
        }

        throw new FileNotFoundException("That asset is not in this source.", entry.Path);
    }

    public bool CanReadModel(AssetEntry entry) => _models.ContainsKey(entry.Id) || IsXenonModel(entry.Id);

    public ValueTask<ModelAsset> ReadModelAsync(AssetEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_models.TryGetValue(entry.Id, out var model) ? model : ReadXenonModel(entry));
    }

    /// <summary>Eurochef and the At World's End exporter both mirror X on the way to glTF.</summary>
    public bool MirrorXForGltf => true;

    /// <summary>A strip's texture index points into its own EDB's texture list.</summary>
    public ValueTask<TextureAsset?> ReadMaterialTextureAsync(AssetEntry model, int textureIndex, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = Owner(model.Id) + "#texture" + textureIndex;
        return ValueTask.FromResult(IsXenonTexture(id) ? ReadXenonTexture(id) : _textures.GetValueOrDefault(id));
    }

    public bool CanReadTexture(AssetEntry entry) => _textures.ContainsKey(entry.Id) || IsXenonTexture(entry.Id);

    public ValueTask<TextureAsset> ReadTextureAsync(AssetEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_textures.TryGetValue(entry.Id, out var texture) ? texture : ReadXenonTexture(entry.Id));
    }

    public bool CanReadAnimation(AssetEntry entry) => _clips.ContainsKey(entry.Id) || IsXenonClip(entry.Id);

    public ValueTask<IReadOnlyList<AnimationClip>> ReadAnimationsAsync(AssetEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IReadOnlyList<AnimationClip>>([_clips.TryGetValue(entry.Id, out var clip) ? clip : ReadXenonClip(entry)]);
    }

    public bool CanReadMap(AssetEntry entry) => _maps.ContainsKey(entry.Id);

    public ValueTask<MapAsset> ReadMapAsync(AssetEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_maps[entry.Id]);
    }

    public ValueTask DisposeAsync()
    {
        _bytes.Clear();
        _slices.Clear();
        _xenonFiles.Clear();
        _xenonResources.Clear();
        return ValueTask.CompletedTask;
    }

    private void AddFile(string id, string path, byte[] bytes, string? container, GameProfile profile, IReadOnlyDictionary<uint, string> names)
    {
        var name = Path.GetFileName(path.Replace('\\', '/'));
        if (XenonEdb.IsXenonEdb(bytes))
        {
            _bytes[id] = bytes;
            AddXenonEdb(id, path, name, bytes, bytes.Length, (at, count) => bytes.AsSpan(at, count).ToArray(), container);
            return;
        }

        if (EdbFile.IsEdb(bytes))
        {
            EdbContents contents;
            try
            {
                contents = EdbFile.Read(bytes, profile, names);
            }
            catch (Exception ex) when (IsDecodeFailure(ex))
            {
                // One bad EDB skips that file, never the whole pack.
                _entries.Add(Entry(id, path, name, AssetKind.Container, bytes.Length, container, ["edb", "unreadable", Describe(ex)]));
                _bytes[id] = bytes;
                return;
            }

            _bytes[id] = bytes;
            if (contents.Notes.Count > 0)
            {
                EdbNotes[id] = contents.Notes;
            }

            _entries.Add(Entry(id, path, name, AssetKind.Container, bytes.Length, container, ["edb", "v" + contents.Version, profile.Id]));
            PublishEdb(id, path, contents);
            return;
        }

        if (name.EndsWith(".sfx", StringComparison.OrdinalIgnoreCase) && bytes.Length >= 4 && bytes[0] == (byte)'M')
        {
            try
            {
                var musx = EurocomAudio.ReadMusx(bytes);
                _bytes[id] = bytes;
                _entries.Add(Entry(id, path, name, AssetKind.Audio, bytes.Length, container, ["musx", "v" + musx.Version, musx.Platform.Trim(), "dat4-not-decoded"]));
                return;
            }
            catch (InvalidDataException)
            {
                // Not every .sfx is MUSX.
            }
        }

        if (LooksLikeBank(bytes))
        {
            try
            {
                var bank = EurocomAudio.ReadBank(bytes);
                _bytes[id] = bytes;
                _entries.Add(Entry(id, path, name, AssetKind.Audio, bytes.Length, container, ["sbnk", bank.Sounds.Length + " sounds"]));
                for (var i = 0; i < bank.Waves.Length; i++)
                {
                    var wave = bank.Waves[i];
                    var waveId = id + "#wave" + i;
                    var sound = bank.Sounds.FirstOrDefault(item => item.Elements.Contains(wave.Hash));
                    var waveName = sound is null || sound.Name.Length == 0 ? wave.Hash.ToString("x8") : sound.Name;
                    _entries.Add(Entry(waveId, path + "/" + waveName, waveName, AssetKind.Audio, wave.Size, path,
                        ["wave", wave.SampleRate + "Hz", wave.Channels + "ch", "dat4-not-decoded"]));
                    if (bank.AudioOffset > 0 && wave.Offset + wave.Size <= bank.AudioSize)
                    {
                        _bytes[waveId] = bytes.AsSpan(bank.AudioOffset + (int)wave.Offset, (int)wave.Size).ToArray();
                    }
                }

                return;
            }
            catch (InvalidDataException)
            {
                // A zero prefix is only a bank when the form parses.
            }
        }

        if (name.EndsWith(".mjp", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var movie = EurocomVideo.ReadMjp(bytes);
                _bytes[id] = bytes;
                _entries.Add(Entry(id, path, name, AssetKind.Raw, bytes.Length, container, ["mjp", movie.Width + "x" + movie.Height, "fps-unknown"]));
                for (var i = 0; i < movie.JpegFrames.Length; i++)
                {
                    var frame = movie.JpegFrames[i];
                    var frameId = id + "#frame" + i;
                    _bytes[frameId] = bytes.AsSpan(frame.Offset, frame.Length).ToArray();
                    _entries.Add(Entry(frameId, path + "/frame-" + i + ".jpg", "frame-" + i + ".jpg", AssetKind.Raw, frame.Length, path, ["jpeg"]));
                }

                return;
            }
            catch (InvalidDataException)
            {
                // Fall through to a raw file.
            }
        }

        var kind = name.EndsWith(".h", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            ? AssetKind.Text
            : AssetKind.Raw;
        _bytes[id] = bytes;
        _entries.Add(Entry(id, path, name, kind, bytes.Length, container, kind == AssetKind.Text ? ["text"] : ["raw"]));
    }

    private void PublishEdb(string id, string path, EdbContents contents)
    {
        for (var i = 0; i < contents.Models.Count; i++)
        {
            var model = contents.Models[i];
            var modelId = id + "#model" + i;
            _models[modelId] = model;
            var tags = new List<string> { "model", model.Vertices.Length + " verts" };
            if (model.Skeleton is not null)
            {
                tags.Add(model.Skeleton.Bones.Length + " bones");
            }

            if (!string.IsNullOrEmpty(model.Note))
            {
                tags.Add(model.Note);
            }

            _entries.Add(Entry(modelId, path + "/" + model.Name, model.Name, AssetKind.Model, model.Vertices.Length * 32, path, tags.ToArray()));
            _bytes[modelId] = _bytes[id];
        }

        for (var i = 0; i < contents.Textures.Count; i++)
        {
            var texture = contents.Textures[i];
            var textureId = id + "#texture" + i;
            _textures[textureId] = texture;
            _entries.Add(Entry(textureId, path + "/" + texture.Name, texture.Name, AssetKind.Texture, texture.Rgba?.Length ?? 0, path,
                [texture.Format, texture.Width + "x" + texture.Height, texture.Decoded ? "decoded" : "header-only"]));
            _bytes[textureId] = _bytes[id];
        }

        for (var i = 0; i < contents.Animations.Count; i++)
        {
            var clip = contents.Animations[i];
            var clipId = id + "#anim" + i;
            _clips[clipId] = clip;
            var rate = clip.FrameRateInferred ? "fps-inferred" : "fps";
            _entries.Add(Entry(clipId, path + "/" + clip.Name, clip.Name, AssetKind.Animation, clip.FrameCount, path,
                [clip.Skeletal ? "skeletal" : "no-skeleton", clip.FrameCount + " frames", rate]));
            _bytes[clipId] = _bytes[id];
        }

        for (var i = 0; i < contents.Maps.Count; i++)
        {
            var map = contents.Maps[i];
            var mapId = id + "#map" + i;
            _maps[mapId] = map;
            _entries.Add(Entry(mapId, path + "/" + map.Name, map.Name, AssetKind.Map, map.NodeCount, path, ["bsp", map.NodeCount + " nodes"]));
            _bytes[mapId] = _bytes[id];
        }
    }

    private static bool TrySlice(Dictionary<string, IVirtualFile> files, (IVirtualFile Bin, FileList List, string Path) archive, FileListEntry item, out IVirtualFile file, out long offset)
    {
        var norm = Normalize(archive.Path);
        var slash = norm.LastIndexOf('/');
        var directory = slash < 0 ? "" : norm[..slash];
        var fileName = slash < 0 ? norm : norm[(slash + 1)..];
        var stem = fileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) ? fileName[..^4] : fileName;
        var sibling = (directory.Length == 0 ? "" : directory + "/") + stem + "." + item.DataFile.ToString("D3");
        offset = item.Offset;
        if (!files.TryGetValue(sibling, out file!))
        {
            return false;
        }

        return item.Offset + item.Length <= file.Size;
    }

    /// <summary>
    /// The Filelist length of an EDB is its base size. The header's file_size (+0x14) covers the
    /// streamed tail stored right after it, which holds most texture pixels and level animations.
    /// </summary>
    internal static int MemberLength(ReadOnlySpan<byte> head, uint listed, long available)
    {
        if (head.Length >= 0x18 && head[0] == 0x4D && head[1] == 0x4F && head[2] == 0x45 && head[3] == 0x47)
        {
            var full = BitConverter.ToUInt32(head[0x14..]);
            if (full > listed && full <= available && full < int.MaxValue)
            {
                return (int)full;
            }
        }

        if (head.Length >= 0x18 && head[0] == 0x47 && head[1] == 0x45 && head[2] == 0x4F && head[3] == 0x4D)
        {
            var full = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head[0x14..]);
            if (full > listed && full <= available && full < int.MaxValue)
            {
                return (int)full;
            }
        }

        return (int)listed;
    }

    private static bool IsDecodeFailure(Exception ex) =>
        ex is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException
            or OverflowException or EndOfStreamException;

    private static string Describe(Exception ex) => ex is InvalidDataException
        ? ex.Message
        : ex.GetType().Name + " at " + (ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim() ?? "?");

    private static bool LooksLikeBank(byte[] bytes)
    {
        var window = Math.Min(bytes.Length, 0x810);
        return window >= 12 && System.Text.Encoding.ASCII.GetString(bytes, 0, window).Contains("FORM", StringComparison.Ordinal);
    }

    private static string Owner(string id)
    {
        var hash = id.IndexOf('#');
        return hash < 0 ? id : id[..hash];
    }

    private static AssetEntry Entry(string id, string path, string name, AssetKind kind, long size, string? container, string[] tags) =>
        new(id, path, string.IsNullOrEmpty(name) ? path : name, kind, size, container, tags);

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    private static byte[] ReadAll(IVirtualFile file)
    {
        using var stream = file.OpenRead();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static byte[] ReadSlice(IVirtualFile file, long offset, int length)
    {
        using var stream = file.OpenRead();
        if (stream.CanSeek)
        {
            stream.Position = offset;
        }

        var buffer = new byte[length];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private static IEnumerable<IVirtualFile> Flatten(IVirtualFile node)
    {
        yield return node;
        if (!node.IsDirectory)
        {
            yield break;
        }

        foreach (var child in node.Children)
        {
            foreach (var nested in Flatten(child))
            {
                yield return nested;
            }
        }
    }
}
