using EliteLevel.AssetStudio.Core;
using EliteLevel.AssetStudio.PluginApi;
using Xunit.Abstractions;

using EliteLevel.AssetStudio.Tests;

namespace EliteLevel.AssetStudio.Plugins.Eurocom.Tests;

/// <summary>
/// Runs only when EGAS_EUROCOM_AWE_ROOT points at a local At World's End game folder.
/// Reads the user's own files read-only; no game bytes are stored in the repository.
/// </summary>
public class LocalGroundTruthTests(ITestOutputHelper output)
{
    private static string? Root => Environment.GetEnvironmentVariable("EGAS_EUROCOM_AWE_ROOT");

    [LocalFact("EGAS_EUROCOM_AWE_ROOT", "a Pirates of the Caribbean: At World's End PC game folder")]
    [Trait("Category", "local")]
    public async Task Whole_game_opens_and_every_edb_decodes_or_reports()
    {
        if (string.IsNullOrEmpty(Root) || !Directory.Exists(Root))
        {
            return;
        }

        await using var mount = await MountedSource.OpenAsync(Root, CancellationToken.None);
        var plugin = new EurocomPlugin();
        await using var source = await plugin.OpenAsync(mount.Files, CancellationToken.None);
        var entries = new List<AssetEntry>();
        await foreach (var entry in source.EnumerateAsync(CancellationToken.None))
        {
            entries.Add(entry);
        }

        foreach (var group in entries.GroupBy(entry => entry.Kind).OrderBy(group => group.Key))
        {
            output.WriteLine($"{group.Key}: {group.Count()}");
        }

        var unreadable = entries.Where(entry => entry.Kind == AssetKind.Container && entry.Tags.Contains("unreadable")).ToList();
        foreach (var reason in unreadable.GroupBy(entry => entry.Tags[^1]).OrderByDescending(group => group.Count()))
        {
            output.WriteLine($"unreadable x{reason.Count()}: {reason.Key}  e.g. {reason.First().Path}");
        }

        var headerOnly = entries.Count(entry => entry.Kind == AssetKind.Texture && entry.Tags.Contains("header-only"));
        output.WriteLine($"unreadable EDB total: {unreadable.Count}; header-only textures: {headerOnly}");
        foreach (var format in entries.Where(entry => entry.Kind == AssetKind.Texture && entry.Tags.Contains("header-only")).GroupBy(entry => entry.Tags[0]))
        {
            output.WriteLine($"  header-only format {format.Key}: {format.Count()}");
        }
        var readers = (ITextureReader)source;
        var notes = new Dictionary<string, int>();
        foreach (var entry in entries.Where(entry => entry.Kind == AssetKind.Texture))
        {
            var texture = await readers.ReadTextureAsync(entry, CancellationToken.None);
            if (!texture.Decoded)
            {
                var key = texture.Format + ": " + (texture.Note ?? "(no note)");
                key = key.Length > 90 ? key[..90] : key;
                notes[key] = notes.GetValueOrDefault(key) + 1;
            }
        }

        foreach (var note in notes.OrderByDescending(pair => pair.Value).Take(12))
        {
            output.WriteLine($"texture not decoded x{note.Value}: {note.Key}");
        }

        var grouped = ((EurocomSource)source).EdbNotes
            .SelectMany(pair => pair.Value.Select(note => (Edb: pair.Key, Note: System.Text.RegularExpressions.Regex.Replace(note, "0x[0-9A-Fa-f]+|\\d+", "#"))))
            .GroupBy(item => item.Note)
            .OrderByDescending(group => group.Count());
        foreach (var group in grouped.Take(15))
        {
            output.WriteLine($"note x{group.Count()}: {group.Key}  e.g. {group.First().Edb}");
        }

        // Census from the At World's End extraction: 369 EDBs, 1,784 animations, every texture in-file.
        Assert.Empty(unreadable);
        Assert.Equal(0, headerOnly);
        Assert.Equal(1784, entries.Count(entry => entry.Kind == AssetKind.Animation));
        Assert.Contains(entries, entry => entry.Kind == AssetKind.Model);
    }
}

