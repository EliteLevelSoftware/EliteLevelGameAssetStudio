namespace EliteLevel.AssetStudio.Tests;

/// <summary>
/// Tests that read a real game need your own copy of it. They are skipped, and say why, until an
/// environment variable points at it. No game data is stored in this repository.
/// </summary>
internal static class LocalData
{
    public static string? SkipReason(string variable, string what)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        var found = (value ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(path => File.Exists(path) || Directory.Exists(path));
        return found ? null : $"Set {variable} to {what} to run this test. It reads your own copy read-only.";
    }
}

/// <summary>A fact that runs only when <paramref name="variable"/> names an existing file or folder.</summary>
public sealed class LocalFactAttribute : FactAttribute
{
    public LocalFactAttribute(string variable, string what)
    {
        Skip = LocalData.SkipReason(variable, what);
    }
}

/// <summary>A theory that runs only when <paramref name="variable"/> lists at least one existing path (';' separated).</summary>
public sealed class LocalTheoryAttribute : TheoryAttribute
{
    public LocalTheoryAttribute(string variable, string what)
    {
        Skip = LocalData.SkipReason(variable, what);
    }
}