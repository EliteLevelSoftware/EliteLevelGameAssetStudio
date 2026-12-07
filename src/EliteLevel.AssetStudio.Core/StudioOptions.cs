namespace EliteLevel.AssetStudio.Core;

public static class ExitCodes
{
    public const int Ok = 0;
    public const int Usage = 1;
    public const int Unreadable = 2;
    public const int KeysRequired = 3;
    public const int NoPlugin = 4;
}

public sealed class StudioOptions
{
    public IReadOnlyList<string>? PluginRoots { get; init; }

    public string? SettingsPath { get; init; }

    public string? PluginId { get; init; }

    public TimeSpan PluginTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public bool IncludeProtected { get; init; }

    /// <summary>Your own prod.keys (or a folder with prod.keys and title.keys). Overrides EGAS_KEYS and Settings.</summary>
    public string? KeysPath { get; init; }
}

public sealed class StudioSettings
{
    public List<string> EnabledCommunityPlugins { get; set; } = [];

    public bool WelcomeDismissed { get; set; }

    /// <summary>Path to the user's own prod.keys, or a folder that holds prod.keys and title.keys. Never a key itself.</summary>
    public string? KeysPath { get; set; }

    public static StudioSettings Load(string path)
    {
        if (!File.Exists(path))
        {
            return new StudioSettings();
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<StudioSettings>(File.ReadAllText(path))
                ?? new StudioSettings();
        }
        catch (System.Text.Json.JsonException)
        {
            return new StudioSettings();
        }
    }

    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = System.Text.Json.JsonSerializer.Serialize(this, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }

    /// <summary>
    /// <c>%AppData%\EliteLevelSoftware\GameAssetStudio\settings.json</c> on Windows, and the matching
    /// Application Support or .config folder elsewhere. Settings from the older EliteLevel folder are copied once.
    /// </summary>
    public static string DefaultPath()
    {
        var target = System.IO.Path.Combine(Locations.Config, "settings.json");
        EnsureMigrated(target);
        return target;
    }

    public static EliteLevel.Paths.AppLocations Locations { get; } = EliteLevel.Paths.AppPaths.For("EliteLevelSoftware", "GameAssetStudio");

    private static readonly object MigrationLock = new();
    private static bool _migrated;

    private static void EnsureMigrated(string target)
    {
        lock (MigrationLock)
        {
            if (_migrated)
            {
                return;
            }

            _migrated = true;
            try
            {
                EliteLevel.Paths.DataMigration.MigrateFile(LegacyPath(), target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A failed copy is retried on the next start. Settings fall back to defaults meanwhile.
            }
        }
    }

    internal static string LegacyPath()
    {
        if (OperatingSystem.IsWindows())
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return System.IO.Path.Combine(root, "EliteLevel", "GameAssetStudio", "settings.json");
        }

        if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return System.IO.Path.Combine(home, "Library", "Application Support", "EliteLevel", "GameAssetStudio", "settings.json");
        }

        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrWhiteSpace(data))
        {
            data = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        }

        return System.IO.Path.Combine(data, "elitelevel", "game-asset-studio", "settings.json");
    }
}