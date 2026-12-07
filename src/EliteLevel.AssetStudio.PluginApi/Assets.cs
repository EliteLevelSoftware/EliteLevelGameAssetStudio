namespace EliteLevel.AssetStudio.PluginApi;

/// <summary>Neutral asset kinds. The host owns viewing and export for each one.</summary>
public enum AssetKind
{
    Raw = 0,
    Container,
    Model,
    Texture,
    Animation,
    Audio,
    Text,
    Map,
    Table
}

/// <summary>One row in the shared asset index.</summary>
public sealed record AssetEntry(
    string Id,
    string Path,
    string Name,
    AssetKind Kind,
    long Size,
    string? ContainerPath,
    IReadOnlyList<string> Tags);

/// <summary>A file or directory the host already mounted. Plugins never see the disc container.</summary>
public interface IVirtualFile
{
    string Name { get; }
    string FullPath { get; }
    bool IsDirectory { get; }
    long Size { get; }
    bool IsProtected { get; }
    IReadOnlyList<IVirtualFile> Children { get; }
    Stream OpenRead();
}

/// <summary>Read-only tree handed to a plugin after the host mounts a source.</summary>
public interface IVirtualFileSystem
{
    string SourceName { get; }
    string? Platform { get; }
    string? VolumeLabel { get; }
    string FormatId { get; }
    IVirtualFile Root { get; }
}

/// <summary>Identity copied from a plugin manifest. The host validates it before any call.</summary>
public sealed record PluginInfo(
    string Id,
    string Name,
    string Version,
    string ApiVersion,
    string Author,
    string License,
    string Game,
    string Engine,
    bool FirstParty,
    IReadOnlyList<string> Platforms,
    IReadOnlyList<string> Capabilities);

public interface IAssetPlugin
{
    PluginInfo Info { get; }

    ValueTask<IAssetSource> OpenAsync(IVirtualFileSystem vfs, CancellationToken cancellationToken);
}

public interface IAssetSource : IAsyncDisposable
{
    IAsyncEnumerable<AssetEntry> EnumerateAsync(CancellationToken cancellationToken);

    ValueTask<Stream> OpenRawAsync(AssetEntry entry, CancellationToken cancellationToken);
}

/// <summary>Optional. A plugin that exposes archives implements this on its source.</summary>
public interface IContainerReader
{
    bool CanRead(AssetEntry entry);

    IAsyncEnumerable<AssetEntry> ListAsync(AssetEntry container, CancellationToken cancellationToken);
}
