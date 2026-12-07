using System.Reflection;
using System.Runtime.Loader;
using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Core;

public sealed class PluginFailedException : Exception
{
    public PluginFailedException(string message) : base(message)
    {
    }

    public PluginFailedException(string message, Exception inner) : base(message, inner)
    {
    }
}

public sealed class LoadedPlugin : IAsyncDisposable
{
    private readonly PluginLoadContext _context;

    private LoadedPlugin(IAssetPlugin plugin, PluginLoadContext context, string assemblyPath)
    {
        Plugin = plugin;
        _context = context;
        AssemblyPath = assemblyPath;
    }

    public IAssetPlugin Plugin { get; }

    public string AssemblyPath { get; }

    public static LoadedPlugin Load(PluginManifest manifest)
    {
        if (!PluginCatalog.ApiSupported(manifest.ApiVersion))
        {
            throw new PluginFailedException(
                $"Plugin {manifest.Name} needs a newer EliteLevel Game Asset Studio (API {manifest.ApiVersion}). Update the app, then open the image again.");
        }

        var assemblyPath = PluginCatalog.ResolveAssembly(manifest);
        if (assemblyPath is null)
        {
            throw new PluginFailedException(
                $"Plugin {manifest.Name} is missing {manifest.Assembly}. Reinstall the plugin folder, then open the image again.");
        }

        var context = new PluginLoadContext(assemblyPath);
        try
        {
            var assembly = context.LoadFromAssemblyPath(assemblyPath);
            var type = assembly.GetType(manifest.EntryType, throwOnError: false);
            if (type is null || !typeof(IAssetPlugin).IsAssignableFrom(type))
            {
                throw new PluginFailedException(
                    $"Plugin {manifest.Name} has no entry type {manifest.EntryType}. The package does not match its manifest.");
            }

            if (Activator.CreateInstance(type) is not IAssetPlugin plugin)
            {
                throw new PluginFailedException(
                    $"Plugin {manifest.Name} could not be constructed. Disable it in Settings > Plugins.");
            }

            return new LoadedPlugin(plugin, context, assemblyPath);
        }
        catch
        {
            context.Unload();
            throw;
        }
    }

    public async ValueTask<IAssetSource> OpenAsync(IVirtualFileSystem vfs, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);
        try
        {
            return await Plugin.OpenAsync(vfs, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PluginFailedException(
                $"Plugin {Plugin.Info.Name} timed out while opening this source. Disable it in Settings > Plugins, or open a smaller folder.");
        }
        catch (PluginFailedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new PluginFailedException(
                $"Plugin {Plugin.Info.Name} failed while opening this source: {ex.Message} Disable it in Settings > Plugins and open the image again.",
                ex);
        }
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            _context.Unload();
        }
        catch (InvalidOperationException)
        {
            // The assembly is still referenced by the plugin instance. The context
            // stays collectible and is released with the session.
        }

        return ValueTask.CompletedTask;
    }

    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public PluginLoadContext(string pluginPath) : base(Path.GetFileNameWithoutExtension(pluginPath), isCollectible: true)
        {
            _resolver = new AssemblyDependencyResolver(pluginPath);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (string.Equals(assemblyName.Name, "EliteLevel.AssetStudio.PluginApi", StringComparison.Ordinal))
            {
                return typeof(IAssetPlugin).Assembly;
            }

            if (string.Equals(assemblyName.Name, "EliteLevel.AssetStudio.Geometry", StringComparison.Ordinal))
            {
                return typeof(Polynomial).Assembly;
            }

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}
