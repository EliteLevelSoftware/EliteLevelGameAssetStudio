using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using EliteLevel.AssetStudio.App;
using EliteLevel.AssetStudio.App.ViewModels;
using EliteLevel.AssetStudio.Core.Tests;
using EliteLevel.AssetStudio.Plugins.Eurocom.Tests;

namespace EliteLevel.AssetStudio.App.Tests;

public class WindowTests
{
    public WindowTests()
    {
        Environment.SetEnvironmentVariable("EGAS_SETTINGS", Path.Combine(Path.GetTempPath(), "egas-ui-settings.json"));
    }

    [AvaloniaFact]
    public void Window_opens_on_the_drop_surface()
    {
        var window = new MainWindow();
        window.Show();
        Assert.NotNull(window.Icon);
        var model = Assert.IsType<MainViewModel>(window.DataContext);
        Assert.True(model.ShowEmpty);
        Assert.Equal("No source open", model.HeroTitle);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "Drop a disc image or game folder");
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "by Elite Level Software");
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), block => block.Text == "v" + ProductCredit.Version);
        var primaries = window.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Classes.Contains("el-primary") && button.IsEffectivelyVisible)
            .ToList();
        Assert.Single(primaries);
        Assert.Equal("Open", primaries[0].Content);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), button => button.Classes.Contains("el-crimson") && button.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Settings_keep_the_keys_path_and_say_when_it_is_missing()
    {
        var settings = Path.Combine(Path.GetTempPath(), "egas-ui-keys-" + Guid.NewGuid().ToString("N") + ".json");
        Environment.SetEnvironmentVariable("EGAS_SETTINGS", settings);
        var model = new MainViewModel();
        var missing = Path.Combine(Path.GetTempPath(), "egas-no-keys", "prod.keys");
        model.KeysPath = missing;
        Assert.Equal(missing, EliteLevel.AssetStudio.Core.StudioSettings.Load(settings).KeysPath);
        Assert.StartsWith("Not found: ", model.KeysStatus);
        Assert.Contains("Settings", model.KeysStatus);
        model.KeysPath = "";
        Assert.Null(EliteLevel.AssetStudio.Core.StudioSettings.Load(settings).KeysPath);
    }

    [AvaloniaFact]
    public async Task Window_opens_a_synthetic_folder_and_shows_the_detection_card()
    {
        var root = Path.Combine(Path.GetTempPath(), "egas-ui", Guid.NewGuid().ToString("N"));
        var usr = Path.Combine(root, "PS3_GAME", "USRDIR");
        Directory.CreateDirectory(usr);
        var payload = Encoding.ASCII.GetBytes("window-bytes");
        await File.WriteAllBytesAsync(Path.Combine(root, "PS3_GAME", "PARAM.SFO"), SyntheticArchives.ParamSfo("BLUS31188"));
        await File.WriteAllBytesAsync(Path.Combine(usr, "Core.cpk"), SyntheticArchives.Cpk([("Items\\Relic.bin", payload)], 6, true));

        var window = new MainWindow();
        window.Show();
        var model = Assert.IsType<MainViewModel>(window.DataContext);
        await model.OpenAsync(root);
        Assert.True(model.ShowBrowser);
        Assert.Equal("Diablo III", model.GameText);
        Assert.Equal("BLUS31188", model.TitleIdText);
        Assert.Contains("Diablo III (console)", model.PluginText);
        var row = Assert.Single(model.Rows, item => item.Name == "Relic.bin");
        model.SelectedRow = row;
        for (var attempt = 0; attempt < 40 && !model.HexText.Contains("77 69 6E 64 6F 77", StringComparison.Ordinal); attempt++)
        {
            await Task.Delay(25);
        }

        Assert.Contains("77 69 6E 64 6F 77", model.HexText);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Window_scrubs_a_eurocom_clip_and_can_hold_it_in_place()
    {
        var root = Path.Combine(Path.GetTempPath(), "egas-ui-eurocom", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        await File.WriteAllBytesAsync(Path.Combine(root, "clip.edb"), Fixtures.AnimEdb());
        var window = new MainWindow();
        window.Show();
        var model = Assert.IsType<MainViewModel>(window.DataContext);
        await model.OpenAsync(root);
        Assert.Equal("Eurocom EngineX", model.EngineText);
        var row = Assert.Single(model.Rows, item => item.Entry.Kind == EliteLevel.AssetStudio.PluginApi.AssetKind.Animation && item.Name.StartsWith("83000000", StringComparison.OrdinalIgnoreCase));
        model.SelectedRow = row;
        for (var attempt = 0; attempt < 40 && model.Clips.Count == 0; attempt++)
        {
            await Task.Delay(25);
        }

        Assert.NotEmpty(model.Clips);
        model.InPlace = false;
        model.Scrub = 0.8;
        Assert.Contains("2.000", model.PoseText);
        model.InPlace = true;
        Assert.Contains("0.000 0.000 0.000", model.PoseText);
        Assert.Contains(window.GetVisualDescendants().OfType<Button>(), button => button.Content as string == "Play");
        window.Close();
    }
}
