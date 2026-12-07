using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Core;

public sealed class AssetIndex
{
    private readonly List<AssetEntry> _entries;

    public AssetIndex(IEnumerable<AssetEntry> entries)
    {
        _entries = entries.ToList();
        Counts = _entries.GroupBy(entry => entry.Kind).ToDictionary(group => group.Key, group => group.Count());
    }

    public IReadOnlyList<AssetEntry> Entries => _entries;

    public IReadOnlyDictionary<AssetKind, int> Counts { get; }

    public int CountOf(AssetKind kind) => Counts.TryGetValue(kind, out var count) ? count : 0;

    public AssetEntry? Find(string id) => _entries.FirstOrDefault(entry => entry.Id == id);

    public IReadOnlyList<AssetEntry> Search(string? query, AssetKind? kind, string? pattern)
    {
        IEnumerable<AssetEntry> rows = _entries;
        if (kind is not null)
        {
            rows = rows.Where(entry => entry.Kind == kind);
        }

        if (!string.IsNullOrWhiteSpace(pattern))
        {
            rows = rows.Where(entry => Glob.IsMatch(entry.Path, pattern) || Glob.IsMatch(entry.Name, pattern));
        }

        var text = query?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return rows.OrderBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        return rows
            .Select(entry => (entry, Rank(entry, text)))
            .Where(pair => pair.Item2 > 0)
            .OrderByDescending(pair => pair.Item2)
            .ThenBy(pair => pair.entry.Path, StringComparer.OrdinalIgnoreCase)
            .Select(pair => pair.entry)
            .ToArray();
    }

    private static int Rank(AssetEntry entry, string query)
    {
        var name = entry.Name;
        var path = entry.Path;
        var rank = 0;
        if (name.Equals(query, StringComparison.OrdinalIgnoreCase))
        {
            rank = Math.Max(rank, 100);
        }
        else if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            rank = Math.Max(rank, 80);
        }
        else if (name.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            rank = Math.Max(rank, 60);
        }

        if (path.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            rank = Math.Max(rank, 40);
        }

        if (entry.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            rank = Math.Max(rank, 50);
        }

        if (entry.Tags.Any(tag => tag.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            rank = Math.Max(rank, 30);
        }

        if (entry.Kind.ToString().Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            rank = Math.Max(rank, 25);
        }

        if (query.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(query[2..], System.Globalization.NumberStyles.HexNumber, null, out var hex)
            && (entry.Id.Contains(hex.ToString(), StringComparison.Ordinal) || entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            rank = Math.Max(rank, 55);
        }

        return rank;
    }
}

public static class FileIndex
{
    public static AssetIndex FromFiles(IVirtualFileSystem vfs)
    {
        var entries = Detector.Flatten(vfs.Root)
            .Where(file => !file.IsDirectory)
            .Select(file => new AssetEntry(
                "file:" + file.FullPath,
                VirtualPath.Normalize(file.FullPath),
                file.Name,
                AssetKind.Raw,
                file.Size,
                null,
                file.IsProtected ? ["protected"] : []))
            .ToArray();
        return new AssetIndex(entries);
    }
}
