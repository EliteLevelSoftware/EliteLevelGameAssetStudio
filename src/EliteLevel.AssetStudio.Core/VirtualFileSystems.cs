using EliteLevel.AssetStudio.PluginApi;
using EliteLevel.Disc.Core;

namespace EliteLevel.AssetStudio.Core;

public sealed class MountedSource : IAsyncDisposable
{
    private MountedSource(IDiscImage? image, IVirtualFileSystem files, string? titleId)
    {
        Image = image;
        Files = files;
        TitleId = titleId;
        Notice = image?.Identity.Notice;
    }

    public IDiscImage? Image { get; }

    public IVirtualFileSystem Files { get; }

    public string? TitleId { get; }

    /// <summary>A note from the disc reader, such as an image that stays encrypted without keys.</summary>
    public string? Notice { get; }

    public static Task<MountedSource> OpenAsync(string path, CancellationToken cancellationToken)
        => OpenAsync(path, null, cancellationToken);

    /// <param name="keysPath">A prod.keys file or a folder holding prod.keys, or null. Only Switch containers use it.</param>
    public static async Task<MountedSource> OpenAsync(string path, string? keysPath, CancellationToken cancellationToken)
    {
        if (Directory.Exists(path) || File.Exists(path))
        {
            try
            {
                var image = await DiscImages.OpenAsync(path, new OpenOptions { KeysDirectory = keysPath }, cancellationToken).ConfigureAwait(false);
                var platform = MapPlatform(image.Identity.Platform);
                var title = FindTitle(image.Root, ref platform);
                var files = new DiscFileSystem(image, platform);
                return new MountedSource(image, files, title);
            }
            catch (DiscFormatException) when (File.Exists(path))
            {
                var files = new LooseFileSystem(path);
                return new MountedSource(null, files, null);
            }
        }

        throw new FileNotFoundException($"Could not find that image or folder: {path}", path);
    }

    public ValueTask DisposeAsync() => Image?.DisposeAsync() ?? ValueTask.CompletedTask;

    private static string? FindTitle(IDiscNode node, ref string? platform)
    {
        string? title = null;
        foreach (var file in Walk(node))
        {
            if (!file.Name.Equals("PARAM.SFO", StringComparison.OrdinalIgnoreCase)
                && !file.Name.Equals("default.xex", StringComparison.OrdinalIgnoreCase)
                && !file.Name.Equals("SYSTEM.CNF", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using var stream = file.OpenRead();
            var found = TitleMetadata.ReadTitleId(stream, file.Name);
            if (string.IsNullOrEmpty(found))
            {
                continue;
            }

            title ??= found;
            platform ??= TitleMetadata.PlatformFromTitleId(found);
            if (file.Name.Equals("default.xex", StringComparison.OrdinalIgnoreCase))
            {
                platform ??= "xbox360";
            }
        }

        return title;
    }

    private static IEnumerable<IDiscNode> Walk(IDiscNode node)
    {
        if (!node.IsDirectory)
        {
            yield return node;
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

    public static string? MapPlatform(string? discPlatform) => discPlatform switch
    {
        "PlayStation 3" => "ps3",
        "PlayStation 2" => "ps2",
        "Xbox 360" => "xbox360",
        "Xbox" => "xbox",
        _ => null
    };

    private sealed class DiscFileSystem : IVirtualFileSystem
    {
        public DiscFileSystem(IDiscImage image, string? platform)
        {
            SourceName = image.Identity.SourceName;
            Platform = platform ?? (image.Identity.FormatId == "folder" ? "folder" : null);
            VolumeLabel = image.Identity.VolumeLabel;
            FormatId = image.Identity.FormatId;
            Root = new DiscFile(image.Root);
        }

        public string SourceName { get; }
        public string? Platform { get; }
        public string? VolumeLabel { get; }
        public string FormatId { get; }
        public IVirtualFile Root { get; }
    }

    private sealed class DiscFile : IVirtualFile
    {
        private readonly IDiscNode _node;

        public DiscFile(IDiscNode node) => _node = node;

        public string Name => _node.Name;
        public string FullPath => _node.FullPath;
        public bool IsDirectory => _node.IsDirectory;
        public long Size => _node.Size;
        public bool IsProtected => _node.IsProtected;
        public IReadOnlyList<IVirtualFile> Children => _node.Children.Select(child => (IVirtualFile)new DiscFile(child)).ToArray();
        public Stream OpenRead() => _node.OpenRead();
    }

    private sealed class LooseFileSystem : IVirtualFileSystem
    {
        public LooseFileSystem(string path)
        {
            SourceName = Path.GetFileName(path);
            Platform = "folder";
            VolumeLabel = SourceName;
            FormatId = "file";
            Root = new LooseFile(path, "/" + Path.GetFileName(path));
        }

        public string SourceName { get; }
        public string? Platform { get; }
        public string? VolumeLabel { get; }
        public string FormatId { get; }
        public IVirtualFile Root { get; }
    }

    private sealed class LooseFile : IVirtualFile
    {
        private readonly string _physical;

        public LooseFile(string physical, string fullPath)
        {
            _physical = physical;
            Name = Path.GetFileName(physical);
            FullPath = fullPath;
            Size = new FileInfo(physical).Length;
        }

        public string Name { get; }
        public string FullPath { get; }
        public bool IsDirectory => false;
        public long Size { get; }
        public bool IsProtected => false;
        public IReadOnlyList<IVirtualFile> Children => [];
        public Stream OpenRead() => new FileStream(_physical, FileMode.Open, FileAccess.Read, FileShare.Read);
    }
}
