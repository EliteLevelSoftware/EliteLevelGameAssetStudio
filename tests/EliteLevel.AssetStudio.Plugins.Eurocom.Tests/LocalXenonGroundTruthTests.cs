using EliteLevel.AssetStudio.Core;
using EliteLevel.AssetStudio.PluginApi;
using Xunit.Abstractions;

using EliteLevel.AssetStudio.Tests;

namespace EliteLevel.AssetStudio.Plugins.Eurocom.Tests;

/// <summary>
/// Runs only when EGAS_EUROCOM_AWE360 points at a local Xbox 360 At World's End disc image or folder.
/// Decodes every texture, entity (with its skeleton and weights) and clip read-only; no game bytes are stored in the repository.
/// </summary>
public class LocalXenonGroundTruthTests(ITestOutputHelper output)
{
    [LocalFact("EGAS_EUROCOM_AWE360", "your Xbox 360 At World's End disc image or folder")]
    [Trait("Category", "local")]
    public async Task Every_xbox360_texture_and_entity_decodes_or_reports()
    {
        var path = Environment.GetEnvironmentVariable("EGAS_EUROCOM_AWE360");
        if (string.IsNullOrEmpty(path) || !(File.Exists(path) || Directory.Exists(path)))
        {
            return;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await using var mount = await MountedSource.OpenAsync(path, CancellationToken.None);
        await using var source = (EurocomSource)await new EurocomPlugin().OpenAsync(mount.Files, CancellationToken.None);
        var entries = new List<AssetEntry>();
        await foreach (var entry in source.EnumerateAsync(CancellationToken.None))
        {
            entries.Add(entry);
        }

        output.WriteLine($"Opened and listed in {clock.Elapsed.TotalSeconds:F1} s");
        foreach (var group in entries.GroupBy(entry => entry.Kind).OrderBy(group => group.Key))
        {
            output.WriteLine($"{group.Key}: {group.Count()}");
        }

        foreach (var group in entries.Where(entry => entry.Tags.Contains("not-decoded")).GroupBy(entry => entry.Tags[1]).OrderByDescending(group => group.Count()))
        {
            output.WriteLine($"  not decoded: {group.Key} x{group.Count()}");
        }

        var unreadable = entries.Count(entry => entry.Tags.Contains("unreadable"));
        output.WriteLine($"Unreadable containers: {unreadable}");
        var failures = new Dictionary<string, int>();
        var examples = new Dictionary<string, string>();
        int textures = 0, decoded = 0, models = 0, textured = 0, rigged = 0, skinnedEntities = 0;
        var formats = new Dictionary<string, int>();
        foreach (var entry in entries.Where(entry => entry.Kind == AssetKind.Texture && entry.Tags.Contains("x360")))
        {
            textures++;
            try
            {
                var texture = await source.ReadTextureAsync(entry, CancellationToken.None);
                formats[texture.Format] = formats.GetValueOrDefault(texture.Format) + 1;
                if (texture.Decoded)
                {
                    decoded++;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException)
            {
                Fail(failures, examples, "texture: " + ex.Message, entry);
            }
        }

        output.WriteLine($"Textures read by {clock.Elapsed.TotalSeconds:F1} s");
        var modelEntries = entries.Where(entry => entry.Kind == AssetKind.Model && entry.Tags.Contains("entity")).ToList();
        foreach (var entry in modelEntries)
        {
            try
            {
                var model = await source.ReadModelAsync(entry, CancellationToken.None);
                models++;
                if (model.Materials.Any(material => material.TextureIndex is not null))
                {
                    textured++;
                }

                if (model.Note?.Contains(" bones", StringComparison.Ordinal) == true || model.Skeleton is not null)
                {
                    skinnedEntities++;
                }

                if (model.Skeleton is not null && model.Skin?.Length == model.Vertices.Length)
                {
                    rigged++;
                }
                else if (model.Note?.Contains(" bones", StringComparison.Ordinal) == true)
                {
                    Fail(failures, examples, "rig: " + model.Note[(model.Note.IndexOf(" bones", StringComparison.Ordinal) + 1)..], entry);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException)
            {
                Fail(failures, examples, "entity: " + ex.Message, entry);
            }
        }

        output.WriteLine($"Entities read by {clock.Elapsed.TotalSeconds:F1} s");
        var clipEntries = entries.Where(entry => entry.Kind == AssetKind.Animation && entry.Tags.Contains("x360")).ToList();
        int clips = 0, frames = 0;
        foreach (var entry in clipEntries)
        {
            try
            {
                var clip = Assert.Single(await source.ReadAnimationsAsync(entry, CancellationToken.None));
                Assert.All(clip.Tracks, track => Assert.Equal(clip.FrameCount, track.Samples.Count));
                Assert.All(clip.Tracks.SelectMany(track => track.Samples), sample => Assert.True(float.IsFinite(sample.Rotation.W)));
                clips++;
                frames += clip.FrameCount;
            }
            catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException)
            {
                Fail(failures, examples, "clip: " + ex.Message, entry);
            }
        }

        output.WriteLine($"Clips read by {clock.Elapsed.TotalSeconds:F1} s");
        output.WriteLine($"Skinned entities: {rigged} with a skeleton and weights of {skinnedEntities}");
        output.WriteLine($"Clips: {clips} decoded of {clipEntries.Count} ({frames:N0} frames)");
        output.WriteLine($"Textures: {decoded} decoded of {textures} ({string.Join(", ", formats.Select(pair => pair.Key + " " + pair.Value))})");
        output.WriteLine($"Entities: {models} decoded of {modelEntries.Count}, {textured} with a texture");
        foreach (var failure in failures.OrderByDescending(pair => pair.Value))
        {
            output.WriteLine($"  {failure.Value} x {failure.Key} (e.g. {examples[failure.Key]})");
        }

        Assert.Equal(0, unreadable);
        Assert.True(textures > 0 && modelEntries.Count > 0);
        Assert.Equal(clipEntries.Count, clips);
        Assert.True(rigged > 0);
    }

    private static void Fail(Dictionary<string, int> failures, Dictionary<string, string> examples, string key, AssetEntry entry)
    {
        failures[key] = failures.GetValueOrDefault(key) + 1;
        examples.TryAdd(key, entry.Path);
    }
}
