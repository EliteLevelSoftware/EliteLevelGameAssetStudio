using EliteLevel.AssetStudio.Core;

namespace EliteLevel.AssetStudio.Core.Tests;

public class KeysTests
{
    [Fact]
    public void Default_location_is_the_standard_switch_folder_and_bundles_nothing()
    {
        var path = KeysLocation.DefaultPath();
        Assert.EndsWith(Path.Combine(".switch", "prod.keys"), path);
        Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path);
    }

    [Fact]
    public void Option_beats_environment_beats_settings_beats_default()
    {
        var dir = Temp();
        var option = Touch(dir, "option.keys");
        var env = Touch(dir, "env.keys");
        var setting = Touch(dir, "setting.keys");
        var fallback = Touch(dir, "default.keys");

        var all = KeysLocation.Resolve(option, env, setting, fallback);
        Assert.Equal(KeysSource.Option, all.Source);
        Assert.Equal(option, all.Path);
        Assert.True(all.Exists);

        Assert.Equal(KeysSource.Environment, KeysLocation.Resolve(null, env, setting, fallback).Source);
        Assert.Equal(KeysSource.Settings, KeysLocation.Resolve(" ", "", setting, fallback).Source);
        var standard = KeysLocation.Resolve(null, null, null, fallback);
        Assert.Equal(KeysSource.Default, standard.Source);
        Assert.Equal(fallback, standard.Path);
    }

    [Fact]
    public void Nothing_configured_and_no_default_file_means_no_keys()
    {
        var none = KeysLocation.Resolve(null, null, null, Path.Combine(Temp(), "missing", "prod.keys"));
        Assert.Equal(KeysSource.None, none.Source);
        Assert.Null(none.Path);
        Assert.False(none.Exists);
    }

    [Fact]
    public void A_folder_counts_only_when_it_holds_prod_keys()
    {
        var dir = Temp();
        var empty = Directory.CreateDirectory(Path.Combine(dir, "empty")).FullName;
        var full = Directory.CreateDirectory(Path.Combine(dir, "full")).FullName;
        Touch(full, "prod.keys");
        Assert.False(KeysLocation.Resolve(empty, null, null, "x").Exists);
        Assert.True(KeysLocation.Resolve(full, null, null, "x").Exists);
    }

    [Fact]
    public async Task A_missing_keys_option_fails_with_a_message_that_says_what_to_do()
    {
        var dir = Temp();
        var file = Path.Combine(dir, "Loose.cpk");
        await File.WriteAllBytesAsync(file, SyntheticArchives.Cpk([("A.txt", new byte[] { 1 })], 7, true));
        var missing = Path.Combine(dir, "nowhere", "prod.keys");
        var options = new StudioOptions { KeysPath = missing, SettingsPath = Path.Combine(dir, "settings.json") };
        var ex = await Assert.ThrowsAsync<KeysNotFoundException>(() => StudioSession.OpenAsync(file, options));
        Assert.Contains(missing, ex.Message);
        Assert.Contains("prod.keys", ex.Message);
        Assert.Contains("does not include keys", ex.Message);
    }

    [Fact]
    public async Task Unused_keys_do_not_stop_a_game_that_does_not_need_them()
    {
        var dir = Temp();
        var file = Path.Combine(dir, "Loose.cpk");
        await File.WriteAllBytesAsync(file, SyntheticArchives.Cpk([("A.txt", new byte[] { 1 })], 7, true));
        var settings = new StudioSettings { KeysPath = Path.Combine(dir, "gone.keys") };
        var settingsPath = Path.Combine(dir, "settings.json");
        settings.Save(settingsPath);
        await using var session = await StudioSession.OpenAsync(file, new StudioOptions { SettingsPath = settingsPath });
        Assert.True(session.PluginBacked);
        Assert.Null(session.KeysNotice);
    }

    [Fact]
    public async Task Opening_a_missing_game_file_names_the_path()
    {
        var path = Path.Combine(Temp(), "No Such Game.iso");
        var ex = await Assert.ThrowsAsync<FileNotFoundException>(() =>
            StudioSession.OpenAsync(path, new StudioOptions { SettingsPath = Path.Combine(Path.GetTempPath(), "egas-keys-test.json") }));
        Assert.Contains("No Such Game.iso", ex.Message);
    }

    [Fact]
    public void Settings_save_the_keys_path_and_never_a_key()
    {
        var path = Path.Combine(Temp(), "settings.json");
        new StudioSettings { KeysPath = "C:\\Keys\\prod.keys" }.Save(path);
        var text = File.ReadAllText(path);
        Assert.Contains("KeysPath", text);
        Assert.Equal("C:\\Keys\\prod.keys", StudioSettings.Load(path).KeysPath);
    }

    [Fact]
    public void Default_settings_live_under_the_elite_level_software_folder()
    {
        var path = StudioSettings.Locations.Config;
        Assert.Contains("EliteLevelSoftware", path);
        Assert.EndsWith("GameAssetStudio", path);
    }

    private static string Temp()
    {
        var path = Path.Combine(Path.GetTempPath(), "egas-keys-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Touch(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, "# placeholder, not a real key file\n");
        return path;
    }
}