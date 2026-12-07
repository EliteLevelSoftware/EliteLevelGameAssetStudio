using Avalonia;
using Avalonia.Fonts.Inter;
using Velopack;

namespace EliteLevel.AssetStudio.App;

internal static class Program
{
    public static string[] StartupArgs { get; private set; } = [];

    [STAThread]
    public static void Main(string[] args)
    {
        // Velopack runs the installer's hooks through this same exe. They must finish before any window opens.
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        if (args.Length > 0 && (args[0].StartsWith("--veloapp-", StringComparison.OrdinalIgnoreCase)
            || args[0].StartsWith("--squirrel-", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        StartupArgs = args;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
