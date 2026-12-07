using System.Text.RegularExpressions;

namespace EliteLevel.AssetStudio.Core;

public static class VirtualPath
{
    public static string Normalize(string path)
    {
        var slash = path.Replace('\\', '/').Trim();
        while (slash.StartsWith("./", StringComparison.Ordinal))
        {
            slash = slash[2..];
        }

        return slash.TrimStart('/');
    }

    public static bool IsUnsafe(string path)
    {
        var parts = Normalize(path).Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Any(part => part == "..");
    }
}

public static class Glob
{
    public static bool IsMatch(string path, string pattern)
    {
        var normalized = VirtualPath.Normalize(path);
        var glob = VirtualPath.Normalize(pattern);
        if (Matches(normalized, glob))
        {
            return true;
        }

        var segments = normalized.Split('/');
        for (var i = 1; i < segments.Length; i++)
        {
            if (Matches(string.Join('/', segments[i..]), glob))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Matches(string path, string glob)
    {
        var regex = "^" + Regex.Escape(glob)
            .Replace(@"\*\*/", "(?:.*/)?", StringComparison.Ordinal)
            .Replace(@"\*\*", ".*", StringComparison.Ordinal)
            .Replace(@"\*", "[^/]*", StringComparison.Ordinal)
            .Replace(@"\?", "[^/]", StringComparison.Ordinal) + "$";
        return Regex.IsMatch(path, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
