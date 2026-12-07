using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Core;

public sealed record MatchedRule(string Kind, string Detail, int Score);

public sealed record PluginScore(PluginManifest Manifest, int Score, bool TitleMatched, IReadOnlyList<MatchedRule> Rules);

public sealed class DetectionReport
{
    public string? Platform { get; init; }
    public string? TitleId { get; init; }
    public string? VolumeLabel { get; init; }
    public string FormatId { get; init; } = "";
    public PluginScore? Winner { get; init; }
    public IReadOnlyList<PluginScore> Contenders { get; init; } = [];
    public bool Ambiguous { get; init; }
    public bool Matched => Winner is not null && !Ambiguous;

    public string Summary
    {
        get
        {
            if (Ambiguous)
            {
                var names = string.Join(" and ", Contenders.Take(2).Select(item => item.Manifest.Name));
                return $"Two plugins can read this image: {names}. Choose one with --plugin.";
            }

            if (Winner is null)
            {
                return "No installed plugin recognises this image. You can still browse its files, or add a plugin in Settings > Plugins.";
            }

            return $"{Winner.Manifest.Game} via {Winner.Manifest.Name} {Winner.Manifest.Version}.";
        }
    }
}

/// <summary>Scores plugin manifests. Plugin assemblies are not loaded.</summary>
public static class Detector
{
    public static DetectionReport Detect(IVirtualFileSystem vfs, string? titleId, IReadOnlyList<PluginManifest> manifests)
    {
        var files = Flatten(vfs.Root).Where(file => !file.IsDirectory).ToArray();
        var scores = new List<PluginScore>();
        foreach (var manifest in manifests)
        {
            var rules = new List<MatchedRule>();
            var title = false;
            foreach (var rule in manifest.Detect)
            {
                var hit = Match(rule, vfs.Platform, titleId, files);
                if (hit is null)
                {
                    continue;
                }

                rules.Add(hit);
                title |= hit.Kind == "titleId";
            }

            var score = rules.Sum(rule => rule.Score);
            if (score > 0)
            {
                scores.Add(new PluginScore(manifest, score, title, rules));
            }
        }

        var titled = scores.Where(score => score.TitleMatched).ToArray();
        var pool = titled.Length > 0 ? titled : scores.ToArray();
        if (pool.Length == 0)
        {
            return new DetectionReport
            {
                Platform = vfs.Platform,
                TitleId = titleId,
                VolumeLabel = vfs.VolumeLabel,
                FormatId = vfs.FormatId
            };
        }

        var best = pool.Max(score => score.Score);
        var winners = pool.Where(score => score.Score == best).ToArray();
        return new DetectionReport
        {
            Platform = vfs.Platform,
            TitleId = titleId,
            VolumeLabel = vfs.VolumeLabel,
            FormatId = vfs.FormatId,
            Winner = winners.Length == 1 ? winners[0] : null,
            Contenders = winners,
            Ambiguous = winners.Length > 1
        };
    }

    private static MatchedRule? Match(DetectRule rule, string? platform, string? titleId, IReadOnlyList<IVirtualFile> files)
    {
        var kind = rule.Kind.Trim();
        if (kind.Equals("titleId", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(titleId) || rule.Match is null)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(rule.Platform)
                && !string.IsNullOrEmpty(platform)
                && !platform.Equals("folder", StringComparison.OrdinalIgnoreCase)
                && !platform.Equals(rule.Platform, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (!rule.Match.Any(match => match.Equals(titleId, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            return new MatchedRule("titleId", titleId, rule.Score);
        }

        if (kind.Equals("path", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var pattern in rule.Glob ?? [])
            {
                var hit = files.FirstOrDefault(file => Glob.IsMatch(file.FullPath, pattern));
                if (hit is not null)
                {
                    return new MatchedRule("path", pattern, rule.Score);
                }
            }

            return null;
        }

        if (kind.Equals("magic", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(rule.Bytes))
            {
                return null;
            }

            var expected = Convert.FromHexString(rule.Bytes.Replace(" ", "", StringComparison.Ordinal));
            foreach (var pattern in rule.Glob ?? ["**/*"])
            {
                foreach (var file in files)
                {
                    if (!Glob.IsMatch(file.FullPath, pattern))
                    {
                        continue;
                    }

                    if (HasMagic(file, rule.Offset, expected, rule.AnyEndian))
                    {
                        return new MatchedRule("magic", rule.Bytes.ToUpperInvariant(), rule.Score);
                    }
                }
            }
        }

        return null;
    }

    private static bool HasMagic(IVirtualFile file, int offset, byte[] expected, bool anyEndian)
    {
        try
        {
            using var stream = file.OpenRead();
            if (!stream.CanSeek || offset < 0 || stream.Length < offset + expected.Length)
            {
                return false;
            }

            stream.Position = offset;
            var found = new byte[expected.Length];
            stream.ReadExactly(found);
            if (found.AsSpan().SequenceEqual(expected))
            {
                return true;
            }

            if (!anyEndian || expected.Length != 4)
            {
                return false;
            }

            var swapped = expected.Reverse().ToArray();
            return found.AsSpan().SequenceEqual(swapped);
        }
        catch (IOException)
        {
            return false;
        }
    }

    public static IEnumerable<IVirtualFile> Flatten(IVirtualFile node)
    {
        yield return node;
        if (!node.IsDirectory)
        {
            yield break;
        }

        foreach (var child in node.Children)
        {
            foreach (var nested in Flatten(child))
            {
                yield return nested;
            }
        }
    }
}
