using Avalonia;
using Avalonia.Fonts.Inter;
using Avalonia.Headless;
using EliteLevel.AssetStudio.App;

[assembly: AvaloniaTestApplication(typeof(EliteLevel.AssetStudio.App.Tests.HeadlessApp))]

namespace EliteLevel.AssetStudio.App.Tests;

public class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .WithInterFont();
}
