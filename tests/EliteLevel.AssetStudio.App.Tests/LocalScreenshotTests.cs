using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using EliteLevel.AssetStudio.App.ViewModels;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.App.Tests;

/// <summary>
/// Local only. With EGAS_SCREENSHOT_SOURCE (a game folder or image) and EGAS_SCREENSHOT_DIR set,
/// opens the source in the real window and saves viewer screenshots. EGAS_SCREENSHOT_ASSETS is a
/// ';' list of asset path suffixes, each optionally followed by '|clip name|scrub'.
/// </summary>
public class LocalScreenshotTests
{
    [AvaloniaFact]
    [Trait("Category", "local")]
    public async Task Viewer_screenshots_of_real_assets()
    {
        var source = Environment.GetEnvironmentVariable("EGAS_SCREENSHOT_SOURCE");
        var outDir = Environment.GetEnvironmentVariable("EGAS_SCREENSHOT_DIR");
        var assets = Environment.GetEnvironmentVariable("EGAS_SCREENSHOT_ASSETS");
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(outDir) || string.IsNullOrEmpty(assets))
        {
            return;
        }

        Environment.SetEnvironmentVariable("EGAS_SETTINGS", Path.Combine(Path.GetTempPath(), "egas-shot-settings.json"));
        Directory.CreateDirectory(outDir);
        var window = new MainWindow { Width = 1600, Height = 1000 };
        window.Show();
        var model = Assert.IsType<MainViewModel>(window.DataContext);
        await model.OpenAsync(source);
        Assert.True(model.ShowBrowser, model.ErrorMessage);
        var index = 0;
        foreach (var spec in assets.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = spec.Split('|');
            var suffix = parts[0].Trim();
            var options = parts.Length > 3 ? parts[3] : "";
            model.SearchText = Path.GetFileName(suffix);
            var row = model.Rows.FirstOrDefault(item => item.Path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            Assert.True(row is not null, $"No asset ends with {suffix}.");
            model.SelectedRow = row;
            for (var attempt = 0; attempt < 400 && !model.ShowViewer; attempt++)
            {
                await Task.Delay(25);
            }

            await Task.Delay(200);
            if (parts.Length > 1 && parts[1].Length > 0)
            {
                var clip = model.Clips.FirstOrDefault(choice => choice.Clip.Name.Equals(parts[1], StringComparison.OrdinalIgnoreCase))
                    ?? model.Clips.FirstOrDefault(choice => choice.Clip.Name.Contains(parts[1], StringComparison.OrdinalIgnoreCase));
                if (clip is not null)
                {
                    model.SelectedClip = clip;
                    model.Scrub = parts.Length > 2 && double.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture, out var scrub) ? scrub : 0.3;
                }
            }

            model.ViewSkeleton = options.Contains("skeleton", StringComparison.OrdinalIgnoreCase);
            model.ViewWireframe = options.Contains("wire", StringComparison.OrdinalIgnoreCase);
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var name = $"{++index:00}-{string.Concat(Path.GetFileName(suffix).Split(Path.GetInvalidFileNameChars()))}.png";
            frame!.Save(Path.Combine(outDir, name));
        }

        window.Close();
    }
}
