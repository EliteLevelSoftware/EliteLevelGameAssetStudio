using System.Reflection;
using System.Text;

namespace EliteLevel.AssetStudio.App;

public static class ProductCredit
{
    public const string ProductName = "Game Asset Studio";
    public const string Credit = "by Elite Level Software";

    public static string Version { get; } = ReadVersion();

    public static string VersionLabel => "v" + Version;

    public static string Line => $"{ProductName} {VersionLabel} · {Credit}";

    public static string Notices { get; } = ReadNotices();

    private static string ReadVersion()
    {
        var informational = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            var value = (plus >= 0 ? informational[..plus] : informational).Trim();
            if (value.Length > 0)
            {
                return value;
            }
        }

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        if (version is null)
        {
            return "0.0.0";
        }

        var build = version.Build < 0 ? 0 : version.Build;
        return $"{version.Major}.{version.Minor}.{build}";
    }

    private static string ReadNotices()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var builder = new StringBuilder();
        AppendResource(assembly, builder, "EliteLevel.AssetStudio.App.THIRD_PARTY_NOTICES");
        return builder.ToString().Trim();
    }

    private static void AppendResource(Assembly assembly, StringBuilder builder, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            return;
        }

        using var reader = new StreamReader(stream);
        if (builder.Length > 0)
        {
            builder.AppendLine();
            builder.AppendLine();
        }

        builder.Append(reader.ReadToEnd().Trim());
    }
}
