namespace EliteLevel.AssetStudio.Core;

/// <summary>Thrown when a keys path the user asked for does not exist.</summary>
public sealed class KeysNotFoundException(string message) : Exception(message);

/// <summary>Thrown when an image is encrypted and no usable keys were supplied.</summary>
public sealed class KeysRequiredException(string message) : Exception(message);

/// <summary>Where a keys path came from. Listed from strongest to weakest.</summary>
public enum KeysSource
{
    None,
    Option,
    Environment,
    Settings,
    Default
}

/// <summary>
/// The keys file Game Asset Studio will hand to the disc reader.
/// <see cref="Path"/> is a prod.keys file, or a folder that holds prod.keys and title.keys.
/// </summary>
public sealed record KeysResolution(string? Path, KeysSource Source, bool Exists)
{
    public string Describe() => Source switch
    {
        KeysSource.Option => "the --keys option",
        KeysSource.Environment => "the " + KeysLocation.EnvironmentVariable + " environment variable",
        KeysSource.Settings => "Settings",
        KeysSource.Default => "the default location",
        _ => "no setting"
    };
}

/// <summary>
/// Finds the user's own Switch keys. No keys ship with the app. Only the path is stored, never a key.
/// Order: the explicit option, then EGAS_KEYS, then the Settings value, then the standard location.
/// </summary>
public static class KeysLocation
{
    public const string EnvironmentVariable = "EGAS_KEYS";

    /// <summary>The place most Switch tools look: <c>~/.switch/prod.keys</c>.</summary>
    public static string DefaultPath() => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".switch", "prod.keys");

    public static KeysResolution Resolve(string? option, StudioSettings settings)
        => Resolve(option, Environment.GetEnvironmentVariable(EnvironmentVariable), settings.KeysPath, DefaultPath());

    public static KeysResolution Resolve(string? option, string? environment, string? setting, string defaultPath)
    {
        if (!string.IsNullOrWhiteSpace(option))
        {
            return Build(option, KeysSource.Option);
        }

        if (!string.IsNullOrWhiteSpace(environment))
        {
            return Build(environment, KeysSource.Environment);
        }

        if (!string.IsNullOrWhiteSpace(setting))
        {
            return Build(setting, KeysSource.Settings);
        }

        return File.Exists(defaultPath)
            ? new KeysResolution(defaultPath, KeysSource.Default, true)
            : new KeysResolution(null, KeysSource.None, false);
    }

    /// <summary>The sentence that tells the user how to supply keys.</summary>
    public static string Hint() =>
        "Point Settings > Switch keys, or egas --keys <path>, at your own prod.keys (or a folder with prod.keys and title.keys). "
        + "The standard location is " + DefaultPath() + ". Game Asset Studio does not include keys and cannot get them for you.";

    private static KeysResolution Build(string raw, KeysSource source)
    {
        var path = raw.Trim().Trim('"');
        try
        {
            path = System.IO.Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new KeysResolution(path, source, false);
        }

        var exists = File.Exists(path)
            || (Directory.Exists(path) && File.Exists(System.IO.Path.Combine(path, "prod.keys")));
        return new KeysResolution(path, source, exists);
    }
}