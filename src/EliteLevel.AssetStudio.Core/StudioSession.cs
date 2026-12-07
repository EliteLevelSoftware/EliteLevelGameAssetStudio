using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Core;

public sealed class StudioSession : IAsyncDisposable, IDisposable
{
    private StudioSession(
        MountedSource mount,
        DetectionReport detection,
        AssetIndex index,
        IAssetSource? source,
        LoadedPlugin? plugin,
        bool pluginBacked,
        string? keysNotice = null)
    {
        Mount = mount;
        Detection = detection;
        Index = index;
        Source = source;
        Plugin = plugin;
        PluginBacked = pluginBacked;
        KeysNotice = keysNotice;
    }

    public MountedSource Mount { get; }

    public DetectionReport Detection { get; }

    public AssetIndex Index { get; }

    public IAssetSource? Source { get; }

    public LoadedPlugin? Plugin { get; }

    public bool PluginBacked { get; }

    /// <summary>Set when the image stays encrypted because keys are missing or unusable. Says what to do.</summary>
    public string? KeysNotice { get; }

    public static async Task<StudioSession> OpenAsync(string path, StudioOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new StudioOptions();
        var settingsPath = options.SettingsPath ?? StudioSettings.DefaultPath();
        var settings = StudioSettings.Load(settingsPath);
        var keys = KeysLocation.Resolve(options.KeysPath, settings);
        if (keys.Source == KeysSource.Option && !keys.Exists)
        {
            throw new KeysNotFoundException($"No keys file was found at {keys.Path}. {KeysLocation.Hint()}");
        }

        var mount = await MountedSource.OpenAsync(path, keys.Exists ? keys.Path : null, cancellationToken).ConfigureAwait(false);
        var keysNotice = ComposeKeysNotice(mount.Notice, keys);
        try
        {
            var manifests = PluginCatalog.Load(options)
                .Where(manifest => PluginCatalog.IsEnabled(manifest, settings))
                .ToArray();
            if (!string.IsNullOrWhiteSpace(options.PluginId))
            {
                manifests = manifests
                    .Where(manifest => manifest.Id.Equals(options.PluginId, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (manifests.Length == 0)
                {
                    throw new PluginFailedException(
                        $"No enabled plugin has id {options.PluginId}. Enable it in Settings > Plugins, or check the id.");
                }
            }

            var detection = Detector.Detect(mount.Files, mount.TitleId, manifests);
            if (!detection.Matched || detection.Winner is null)
            {
                return new StudioSession(mount, detection, FileIndex.FromFiles(mount.Files), null, null, false, keysNotice);
            }

            var loaded = LoadedPlugin.Load(detection.Winner.Manifest);
            try
            {
                var source = await loaded.OpenAsync(mount.Files, options.PluginTimeout, cancellationToken).ConfigureAwait(false);
                var entries = new List<AssetEntry>();
                await foreach (var entry in source.EnumerateAsync(cancellationToken).ConfigureAwait(false))
                {
                    entries.Add(entry);
                }

                return new StudioSession(mount, detection, new AssetIndex(entries), source, loaded, true, keysNotice);
            }
            catch
            {
                await loaded.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch
        {
            await mount.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static string? ComposeKeysNotice(string? notice, KeysResolution keys)
    {
        if (string.IsNullOrWhiteSpace(notice))
        {
            return null;
        }

        var text = notice.Trim();
        if (keys.Path is not null && !keys.Exists)
        {
            text += $" No keys file was found at {keys.Path} (from {keys.Describe()}).";
        }

        return text + " " + KeysLocation.Hint();
    }

    public async ValueTask<Stream> OpenRawAsync(AssetEntry entry, CancellationToken cancellationToken)
    {
        if (Source is not null)
        {
            return await Source.OpenRawAsync(entry, cancellationToken).ConfigureAwait(false);
        }

        var file = Detector.Flatten(Mount.Files.Root)
            .FirstOrDefault(item => !item.IsDirectory && ("file:" + item.FullPath) == entry.Id);
        if (file is null)
        {
            throw new FileNotFoundException("That asset is not in the open source.", entry.Path);
        }

        return file.OpenRead();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        if (Source is not null)
        {
            await Source.DisposeAsync().ConfigureAwait(false);
        }

        if (Plugin is not null)
        {
            await Plugin.DisposeAsync().ConfigureAwait(false);
        }

        await Mount.DisposeAsync().ConfigureAwait(false);
    }
}
