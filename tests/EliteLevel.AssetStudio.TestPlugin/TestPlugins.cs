using System.Runtime.CompilerServices;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.TestPlugin;

public sealed class ThrowPlugin : IAssetPlugin
{
    public PluginInfo Info { get; } = InfoFor("elitelevel.test.throw", "Throw plugin");

    public ValueTask<IAssetSource> OpenAsync(IVirtualFileSystem vfs, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("synthetic failure");

    internal static PluginInfo InfoFor(string id, string name) => new(
        id, name, "0.1.0", "0.1", "Test", "MIT", "Test", "Test", false, ["folder"], ["containers"]);
}

public sealed class HangPlugin : IAssetPlugin
{
    public PluginInfo Info { get; } = ThrowPlugin.InfoFor("elitelevel.test.hang", "Hang plugin");

    public async ValueTask<IAssetSource> OpenAsync(IVirtualFileSystem vfs, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        throw new InvalidOperationException("unreachable");
    }
}

public sealed class EmptyPlugin : IAssetPlugin
{
    public PluginInfo Info { get; } = ThrowPlugin.InfoFor("elitelevel.test.empty", "Empty plugin");

    public ValueTask<IAssetSource> OpenAsync(IVirtualFileSystem vfs, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IAssetSource>(new EmptySource());

    private sealed class EmptySource : IAssetSource
    {
        public async IAsyncEnumerable<AssetEntry> EnumerateAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public ValueTask<Stream> OpenRawAsync(AssetEntry entry, CancellationToken cancellationToken) =>
            throw new FileNotFoundException(entry.Path);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
