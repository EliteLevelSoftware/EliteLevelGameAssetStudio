using System.Collections.ObjectModel;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EliteLevel.AssetStudio.App;
using EliteLevel.AssetStudio.Core;
using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;
using EliteLevel.AssetStudio.Rendering;

namespace EliteLevel.AssetStudio.App.ViewModels;

public partial class AssetNode : ObservableObject
{
    public required string Name { get; init; }
    public AssetEntry? Entry { get; init; }
    public ObservableCollection<AssetNode> Children { get; } = [];
}

public partial class AssetRow : ObservableObject
{
    public required AssetEntry Entry { get; init; }
    public string Name => Entry.Name;
    public string Path => Entry.Path;
    public string Meta => $"{Entry.Kind}  {Entry.Size} B";
}

public partial class PluginRow : ObservableObject
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public required bool Community { get; init; }
    public required bool Enabled { get; init; }
    public bool CanEnable => Community && !Enabled;
}

public sealed class ClipChoice
{
    public required AnimationClip Clip { get; init; }
    public bool Shared { get; init; }
    public string Name => Shared ? Clip.Name + "  (shared rig)" : Clip.Name;
}

public partial class MainViewModel : ObservableObject
{
    private readonly string _settingsPath;
    private readonly AnimationClock _clock = new();
    private DispatcherTimer? _timer;
    private StudioSession? _session;
    private AssetKind? _kind;
    private int _previewGeneration;
    private bool _scrubLock;
    private bool _loadingSettings;

    public MainViewModel()
    {
        _settingsPath = Environment.GetEnvironmentVariable("EGAS_SETTINGS") ?? StudioSettings.DefaultPath();
        ShowEmpty = true;
        _loadingSettings = true;
        KeysPath = StudioSettings.Load(_settingsPath).KeysPath ?? "";
        _loadingSettings = false;
        RefreshKeysStatus();
        RefreshPlugins();
    }

    public ObservableCollection<AssetNode> Roots { get; } = [];
    public ObservableCollection<AssetRow> Rows { get; } = [];
    public ObservableCollection<PluginRow> Plugins { get; } = [];
    public ObservableCollection<ClipChoice> Clips { get; } = [];

    [ObservableProperty] private bool showEmpty = true;
    [ObservableProperty] private bool isLoading;
    [ObservableProperty] private bool showError;
    [ObservableProperty] private bool showBrowser;
    [ObservableProperty] private bool showSettings;
    [ObservableProperty] private bool showHelp;
    [ObservableProperty] private string errorMessage = "";
    [ObservableProperty] private string errorDetail = "";
    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private string heroTitle = "No source open";
    [ObservableProperty] private string heroEyebrow = "Source";
    [ObservableProperty] private string heroChips = "";
    [ObservableProperty] private string heroMeta = "";
    [ObservableProperty] private string detailTitle = "Detection";
    [ObservableProperty] private string platformText = "-";
    [ObservableProperty] private string titleIdText = "-";
    [ObservableProperty] private string gameText = "-";
    [ObservableProperty] private string engineText = "-";
    [ObservableProperty] private string pluginText = "-";
    [ObservableProperty] private string whyText = "";
    [ObservableProperty] private string hexText = "";
    [ObservableProperty] private string hexPath = "";
    [ObservableProperty] private string statusText = "Read-only";
    [ObservableProperty] private int allCount;
    [ObservableProperty] private int containerCount;
    [ObservableProperty] private int rawCount;
    [ObservableProperty] private int tableCount;
    [ObservableProperty] private int modelCount;
    [ObservableProperty] private int textureCount;
    [ObservableProperty] private int animationCount;
    [ObservableProperty] private bool isAll = true;
    [ObservableProperty] private bool isContainers;
    [ObservableProperty] private bool isRaw;
    [ObservableProperty] private bool isTables;
    [ObservableProperty] private bool isModels;
    [ObservableProperty] private bool isTextures;
    [ObservableProperty] private bool isAnimations;
    [ObservableProperty] private bool showPreview;
    [ObservableProperty] private bool isPlaying;
    [ObservableProperty] private bool inPlace = true;
    [ObservableProperty] private double scrub;
    [ObservableProperty] private string poseText = "";
    [ObservableProperty] private Bitmap? previewImage;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowViewer))] private bool showModelViewer;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowViewer))] private bool showTextureViewer;
    [ObservableProperty] private LoadedModel? viewerModel;
    [ObservableProperty] private IReadOnlyList<BonePose>? viewerPose;
    [ObservableProperty] private bool viewTextures = true;
    [ObservableProperty] private bool viewWireframe;
    [ObservableProperty] private bool viewSkeleton;
    [ObservableProperty] private bool viewCollision;
    [ObservableProperty] private int resetView;
    [ObservableProperty] private string viewerCaption = "";
    [ObservableProperty] private ClipChoice? selectedClip;
    [ObservableProperty] private bool isSettings;
    [ObservableProperty] private string keysPath = "";
    [ObservableProperty] private string keysStatus = "";
    [ObservableProperty] private bool isHelp;
    [ObservableProperty] private AssetRow? selectedRow;
    [ObservableProperty] private string sourceLabel = "No source";
    [ObservableProperty] private bool showAbout;
    [ObservableProperty] private bool showCredit = true;
    [ObservableProperty] private bool showCreditName = true;

    public string ProductName => ProductCredit.ProductName;
    public string VersionLabel => ProductCredit.VersionLabel;
    public string CreditLine => ProductCredit.Line;
    public string NoticesText => ProductCredit.Notices;

    public bool ShowViewer => ShowModelViewer || ShowTextureViewer;

    public string Page => IsSettings ? "settings"
        : IsHelp ? "help"
        : IsModels ? "models"
        : IsTextures ? "textures"
        : IsAnimations ? "animations"
        : IsContainers ? "containers"
        : IsRaw ? "raw"
        : IsTables ? "tables"
        : "all";

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedRowChanged(AssetRow? value)
    {
        _ = LoadHexAsync(value);
        _ = LoadPreviewAsync(value);
    }

    partial void OnSelectedClipChanged(ClipChoice? value)
    {
        _clock.SetClip(value?.Clip);
        _clock.InPlace = InPlace;
        IsPlaying = false;
        _timer?.Stop();
        PublishPose(resetScrub: true);
    }

    partial void OnInPlaceChanged(bool value)
    {
        _clock.InPlace = value;
        PublishPose(resetScrub: false);
    }

    partial void OnScrubChanged(double value)
    {
        if (_scrubLock || SelectedClip is null)
        {
            return;
        }

        _clock.Scrub((float)value);
        PublishPose(resetScrub: false);
    }

    public async Task OpenAsync(string path)
    {
        IsLoading = true;
        ShowEmpty = false;
        ShowError = false;
        ShowBrowser = false;
        ErrorMessage = "";
        try
        {
            if (_session is not null)
            {
                await _session.DisposeAsync().ConfigureAwait(true);
            }

            _session = await StudioSession.OpenAsync(path, new StudioOptions { SettingsPath = _settingsPath }).ConfigureAwait(true);
            RefreshKeysStatus();
            var detection = _session.Detection;
            HeroTitle = string.IsNullOrWhiteSpace(detection.VolumeLabel) ? _session.Mount.Files.SourceName : detection.VolumeLabel;
            HeroEyebrow = "Source";
            var game = detection.Winner?.Manifest.Game ?? "Unrecognised";
            var plugin = detection.Winner is null ? "No plugin" : $"{detection.Winner.Manifest.Name} {detection.Winner.Manifest.Version}";
            HeroChips = $"{detection.Platform ?? "folder"}|{game}";
            HeroMeta = $"{_session.Index.Entries.Count} assets|{plugin}";
            PlatformText = detection.Platform ?? "-";
            TitleIdText = detection.TitleId ?? "-";
            GameText = detection.Winner?.Manifest.Game ?? "-";
            EngineText = detection.Winner?.Manifest.Engine ?? "-";
            PluginText = plugin;
            WhyText = detection.Winner is null
                ? (_session.KeysNotice ?? detection.Summary)
                : string.Join("  ", detection.Winner.Rules.Select(rule => $"{rule.Kind} {rule.Detail}"));
            DetailTitle = detection.Winner?.Manifest.Game ?? "No plugin matched";
            SourceLabel = _session.Mount.Files.SourceName;
            AllCount = _session.Index.Entries.Count;
            ContainerCount = _session.Index.CountOf(AssetKind.Container);
            RawCount = _session.Index.CountOf(AssetKind.Raw);
            TableCount = _session.Index.CountOf(AssetKind.Table);
            ModelCount = _session.Index.CountOf(AssetKind.Model);
            TextureCount = _session.Index.CountOf(AssetKind.Texture);
            AnimationCount = _session.Index.CountOf(AssetKind.Animation);
            StatusText = detection.Matched ? "Read-only" : (_session.KeysNotice is null ? "No plugin" : "Keys needed");
            RebuildTree();
            ShowAll();
            ShowBrowser = true;
            ShowSettings = false;
            ShowHelp = false;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            ErrorDetail = ex.ToString();
            ShowError = true;
            ShowEmpty = false;
            ShowBrowser = false;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void ShowAll() => SetKind(null, all: true);

    [RelayCommand]
    private void ShowContainers() => SetKind(AssetKind.Container, containers: true);

    [RelayCommand]
    private void ShowRaw() => SetKind(AssetKind.Raw, raw: true);

    [RelayCommand]
    private void ShowTables() => SetKind(AssetKind.Table, tables: true);

    [RelayCommand]
    private void ShowModels() => SetKind(AssetKind.Model, models: true);

    [RelayCommand]
    private void ShowTextures() => SetKind(AssetKind.Texture, textures: true);

    [RelayCommand]
    private void ShowAnimations() => SetKind(AssetKind.Animation, animations: true);

    [RelayCommand]
    private void TogglePlayback()
    {
        if (SelectedClip is null)
        {
            return;
        }

        if (IsPlaying)
        {
            _clock.Pause();
            IsPlaying = false;
            _timer?.Stop();
            return;
        }

        _clock.InPlace = InPlace;
        _clock.Play();
        IsPlaying = true;
        _timer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick -= OnTick;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    [RelayCommand]
    private void ShowSettingsPage()
    {
        IsAll = IsContainers = IsRaw = IsTables = IsModels = IsTextures = IsAnimations = IsHelp = false;
        IsSettings = true;
        ShowSettings = true;
        ShowHelp = false;
        ShowBrowser = _session is not null;
        OnPropertyChanged(nameof(Page));
        RefreshPlugins();
    }

    [RelayCommand]
    private void ShowAboutDialog() => ShowAbout = true;

    [RelayCommand]
    private void CloseAbout() => ShowAbout = false;

    public void UpdateCredit(double width)
    {
        ShowCredit = width >= 260;
        ShowCreditName = width >= 360;
    }

    [RelayCommand]
    private void ShowHelpPage()
    {
        IsAll = IsContainers = IsRaw = IsTables = IsModels = IsTextures = IsAnimations = IsSettings = false;
        IsHelp = true;
        ShowHelp = true;
        ShowSettings = false;
        OnPropertyChanged(nameof(Page));
    }

    [RelayCommand]
    private void EnablePlugin(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        var settings = StudioSettings.Load(_settingsPath);
        if (!settings.EnabledCommunityPlugins.Contains(id, StringComparer.OrdinalIgnoreCase))
        {
            settings.EnabledCommunityPlugins.Add(id);
            settings.Save(_settingsPath);
        }

        RefreshPlugins();
        StatusText = "Plugin enabled. Open the source again.";
    }

    public async Task ExportAsync(string destination)
    {
        if (_session is null)
        {
            return;
        }

        var rows = _session.Index.Search(SearchText, _kind, null);
        var source = new SessionSource(_session);
        var result = await RawExport.WriteAsync(source, rows, destination, skipExisting: true, includeProtected: false, CancellationToken.None)
            .ConfigureAwait(true);
        StatusText = $"Exported {result.Written}";
    }

    private void SetKind(AssetKind? kind, bool all = false, bool containers = false, bool raw = false, bool tables = false, bool models = false, bool textures = false, bool animations = false)
    {
        _kind = kind;
        IsAll = all;
        IsContainers = containers;
        IsRaw = raw;
        IsTables = tables;
        IsModels = models;
        IsTextures = textures;
        IsAnimations = animations;
        IsSettings = false;
        IsHelp = false;
        ShowSettings = false;
        ShowHelp = false;
        ShowBrowser = _session is not null;
        OnPropertyChanged(nameof(Page));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        Rows.Clear();
        if (_session is null)
        {
            return;
        }

        foreach (var entry in _session.Index.Search(SearchText, _kind, null))
        {
            Rows.Add(new AssetRow { Entry = entry });
        }
    }

    private void RebuildTree()
    {
        Roots.Clear();
        if (_session is null)
        {
            return;
        }

        var root = new Dictionary<string, AssetNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _session.Index.Entries.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase))
        {
            var parts = entry.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                continue;
            }

            if (!root.TryGetValue(parts[0], out var node))
            {
                node = new AssetNode { Name = parts[0], Entry = parts.Length == 1 ? entry : null };
                root[parts[0]] = node;
                Roots.Add(node);
            }

            var current = node;
            for (var i = 1; i < parts.Length; i++)
            {
                var existing = current.Children.FirstOrDefault(child => child.Name.Equals(parts[i], StringComparison.OrdinalIgnoreCase));
                if (existing is null)
                {
                    existing = new AssetNode { Name = parts[i], Entry = i == parts.Length - 1 ? entry : null };
                    current.Children.Add(existing);
                }

                current = existing;
            }
        }
    }

    private async Task LoadHexAsync(AssetRow? row)
    {
        if (row is null || _session is null)
        {
            HexText = "";
            HexPath = "";
            return;
        }

        HexPath = row.Path;
        try
        {
            await using var stream = await _session.OpenRawAsync(row.Entry, CancellationToken.None).ConfigureAwait(true);
            var buffer = new byte[1024];
            var read = await stream.ReadAsync(buffer).ConfigureAwait(true);
            HexText = FormatHex(buffer.AsSpan(0, read), row.Entry.Size);
        }
        catch (Exception ex)
        {
            HexText = ex.Message;
        }
    }

    partial void OnKeysPathChanged(string value)
    {
        if (_loadingSettings)
        {
            return;
        }

        var settings = StudioSettings.Load(_settingsPath);
        settings.KeysPath = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        settings.Save(_settingsPath);
        RefreshKeysStatus();
    }

    private void RefreshKeysStatus()
    {
        var resolved = KeysLocation.Resolve(null, StudioSettings.Load(_settingsPath));
        KeysStatus = resolved.Source switch
        {
            KeysSource.None => "No keys file found. Only encrypted Nintendo Switch images need one. Standard location: " + KeysLocation.DefaultPath(),
            _ when resolved.Exists => "Using " + resolved.Path + " (from " + resolved.Describe() + ")",
            _ => "Not found: " + resolved.Path + " (from " + resolved.Describe() + ")"
        };
    }

    private void RefreshPlugins()
    {
        Plugins.Clear();
        var settings = StudioSettings.Load(_settingsPath);
        foreach (var manifest in PluginCatalog.Load(new StudioOptions { SettingsPath = _settingsPath }))
        {
            var enabled = PluginCatalog.IsEnabled(manifest, settings);
            var api = PluginCatalog.ApiSupported(manifest.ApiVersion)
                ? ""
                : "  Needs a newer EliteLevel Game Asset Studio";
            Plugins.Add(new PluginRow
            {
                Id = manifest.Id,
                Label = $"{manifest.Name} {manifest.Version}  {(enabled ? "enabled" : "disabled")}{api}",
                Community = !manifest.FirstParty,
                Enabled = enabled
            });
        }
    }

    private static string FormatHex(ReadOnlySpan<byte> data, long total)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < data.Length; i += 16)
        {
            builder.Append($"{i:X8}  ");
            var count = Math.Min(16, data.Length - i);
            for (var column = 0; column < 16; column++)
            {
                builder.Append(column < count ? $"{data[i + column]:X2} " : "   ");
            }

            builder.Append(' ');
            for (var column = 0; column < count; column++)
            {
                var value = data[i + column];
                builder.Append(value is >= 32 and < 127 ? (char)value : '.');
            }

            builder.AppendLine();
        }

        if (total > data.Length)
        {
            builder.Append($"{total - data.Length} more bytes");
        }

        return builder.ToString();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        _clock.Advance(0.033f);
        if (!_clock.Playing)
        {
            IsPlaying = false;
            _timer?.Stop();
        }

        PublishPose(resetScrub: false);
    }

    private async Task LoadPreviewAsync(AssetRow? row)
    {
        var generation = ++_previewGeneration;
        _timer?.Stop();
        IsPlaying = false;
        Clips.Clear();
        SelectedClip = null;
        ShowPreview = false;
        ShowModelViewer = false;
        ShowTextureViewer = false;
        ViewerModel = null;
        ViewerPose = null;
        PreviewImage = null;
        PoseText = "";
        ViewerCaption = "";
        if (row is null || _session?.Source is null)
        {
            return;
        }

        try
        {
            var entry = row.Entry;
            if (_session.Source is ITextureReader textures && textures.CanReadTexture(entry))
            {
                var texture = await textures.ReadTextureAsync(entry, CancellationToken.None).ConfigureAwait(true);
                if (texture.Decoded && texture.Rgba is not null && texture.Width > 0 && texture.Height > 0)
                {
                    PreviewImage = RgbaBitmap(texture.Rgba, texture.Width, texture.Height);
                    PoseText = $"{texture.Width} x {texture.Height}  {texture.Format}";
                    ViewerCaption = $"{texture.Name}   {texture.Width} x {texture.Height}   {texture.Format}";
                    ShowTextureViewer = true;
                }
            }

            LoadedModel? loaded = null;
            var shared = new List<ClipRef>();
            if (_session.Source is IModelReader models && models.CanReadModel(entry))
            {
                loaded = await SceneLoader.LoadModelAsync(_session, entry, CancellationToken.None).ConfigureAwait(true);
                if (loaded is not null && loaded.BoneCount > 0)
                {
                    shared.AddRange(await SceneLoader.FindClipsAsync(_session, entry, loaded.BoneCount, CancellationToken.None).ConfigureAwait(true));
                }
            }

            if (_session.Source is IAnimationReader animations && animations.CanReadAnimation(entry))
            {
                foreach (var clip in await animations.ReadAnimationsAsync(entry, CancellationToken.None).ConfigureAwait(true))
                {
                    Clips.Add(new ClipChoice { Clip = clip });
                }

                if (Clips.Count > 0)
                {
                    loaded = await SceneLoader.FindModelForClipAsync(_session, entry, Clips[0].Clip, CancellationToken.None).ConfigureAwait(true);
                }
            }

            foreach (var clip in shared)
            {
                Clips.Add(new ClipChoice { Clip = clip.Clip, Shared = !clip.SameContainer });
            }

            if (generation != _previewGeneration)
            {
                return;
            }

            if (loaded is not null && loaded.Model.Vertices.Length > 0)
            {
                ViewerModel = loaded;
                var model = loaded.Model;
                var triangles = model.Surfaces.Where(surface => !surface.Collision).Sum(surface => surface.Indices.Length / 3);
                var bones = loaded.BoneCount > 0 ? $"   {loaded.BoneCount} bones" : "";
                var wearer = entry.Kind == AssetKind.Animation ? $"   on {loaded.Entry.Name}" : "";
                ViewerCaption = $"{model.Name}   {model.Vertices.Length:N0} verts   {triangles:N0} tris   {loaded.Textures.Count} textures{bones}{wearer}";
                ShowModelViewer = true;
                ShowTextureViewer = false;
                ShowPreview = true;
            }

            if (Clips.Count > 0)
            {
                SelectedClip = Clips[0];
                ShowPreview = true;
            }
            else
            {
                PublishPose(resetScrub: true);
            }
        }
        catch (Exception ex)
        {
            PoseText = ex.Message;
        }
    }

    [RelayCommand]
    private void ResetViewer() => ResetView++;

    /// <summary>Writes the model in the viewer to a .glb with its textures, skin and the clip in use.</summary>
    public async Task<string?> ExportGltfAsync(string path)
    {
        var loaded = ViewerModel;
        if (loaded is null)
        {
            return null;
        }

        IReadOnlyList<AnimationClip> clips = SelectedClip is null ? [] : [SelectedClip.Clip];
        var bytes = await Task.Run(() => GltfExporter.ExportGlb(loaded.Model, loaded.Texture, clips, new GltfExportOptions { MirrorX = loaded.MirrorXForGltf })).ConfigureAwait(true);
        await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(true);
        StatusText = $"Saved {Path.GetFileName(path)}";
        return path;
    }

    private void PublishPose(bool resetScrub)
    {
        var pose = _clock.Sample();
        if (pose.Count > 0)
        {
            var root = pose[0];
            var rate = _clock.Clip is { FrameRateInferred: true } ? "inferred" : "stored";
            PoseText = $"frame {_clock.Frame}  {root.Name}  {root.Translation.X:0.000} {root.Translation.Y:0.000} {root.Translation.Z:0.000}  {rate}";
        }

        if (_clock.Duration > 0f && !_scrubLock)
        {
            _scrubLock = true;
            if (resetScrub)
            {
                Scrub = 0;
            }
            else if (IsPlaying)
            {
                Scrub = _clock.Time / _clock.Duration;
            }

            _scrubLock = false;
        }

        if (ViewerModel is not null)
        {
            ViewerPose = pose.Count > 0 ? pose : null;
        }
    }

    private static Bitmap RgbaBitmap(byte[] rgba, int width, int height)
    {
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var frame = bitmap.Lock();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var source = (y * width + x) * 4;
                var target = frame.Address + y * frame.RowBytes + x * 4;
                System.Runtime.InteropServices.Marshal.WriteByte(target, rgba[source + 2]);
                System.Runtime.InteropServices.Marshal.WriteByte(target + 1, rgba[source + 1]);
                System.Runtime.InteropServices.Marshal.WriteByte(target + 2, rgba[source]);
                System.Runtime.InteropServices.Marshal.WriteByte(target + 3, rgba[source + 3]);
            }
        }

        return bitmap;
    }

    private sealed class SessionSource : IAssetSource
    {
        private readonly StudioSession _session;

        public SessionSource(StudioSession session) => _session = session;

        public async IAsyncEnumerable<AssetEntry> EnumerateAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var entry in _session.Index.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return entry;
            }

            await Task.CompletedTask;
        }

        public ValueTask<Stream> OpenRawAsync(AssetEntry entry, CancellationToken cancellationToken) =>
            _session.OpenRawAsync(entry, cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
