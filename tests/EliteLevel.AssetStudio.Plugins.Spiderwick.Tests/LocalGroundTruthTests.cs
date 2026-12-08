using EliteLevel.AssetStudio.Core;
using EliteLevel.AssetStudio.PluginApi;
using Xunit.Abstractions;

using EliteLevel.AssetStudio.Tests;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick.Tests;

/// <summary>
/// Runs only when EGAS_SPIDERWICK_PS2 points at a local PS2 disc image or folder of The Spiderwick Chronicles.
/// Decodes every texture, prop and level read-only; no game bytes are stored in the repository.
/// </summary>
public class LocalGroundTruthTests(ITestOutputHelper output)
{
    [LocalFact("EGAS_SPIDERWICK_PS2", "your PS2 disc image or folder of The Spiderwick Chronicles")]
    [Trait("Category", "local")]
    public async Task Every_texture_prop_and_level_decodes_or_reports()
    {
        var path = Environment.GetEnvironmentVariable("EGAS_SPIDERWICK_PS2");
        if (string.IsNullOrEmpty(path) || !(File.Exists(path) || Directory.Exists(path)))
        {
            return;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await using var mount = await MountedSource.OpenAsync(path, CancellationToken.None);
        output.WriteLine($"Title {mount.TitleId}, platform {mount.Files.Platform}");
        await using var source = (SpiderwickSource)await new SpiderwickPlugin().OpenAsync(mount.Files, CancellationToken.None);
        var entries = new List<AssetEntry>();
        await foreach (var entry in source.EnumerateAsync(CancellationToken.None))
        {
            entries.Add(entry);
        }

        output.WriteLine($"Opened and listed {entries.Count} assets in {clock.Elapsed.TotalSeconds:F1} s");
        foreach (var group in entries.GroupBy(entry => entry.Kind).OrderBy(group => group.Key))
        {
            output.WriteLine($"  {group.Key}: {group.Count()}");
        }

        foreach (var group in entries.Where(entry => entry.ContainerPath is not null).GroupBy(entry => entry.Tags.ElementAtOrDefault(1) ?? "").OrderByDescending(group => group.Count()))
        {
            output.WriteLine($"  member type {group.Key}: {group.Count()}");
        }

        Assert.DoesNotContain(entries, entry => entry.Tags.Contains("unreadable"));
        output.WriteLine($"  linked characters {source.LinkedCharacters}, linked clips {source.LinkedClips}");
        var formats = new Dictionary<string, (int All, int Decoded)>();
        var swizzled = 0;
        var failures = new List<string>();
        foreach (var entry in entries.Where(entry => entry.Kind == AssetKind.Texture))
        {
            try
            {
                var texture = await source.ReadTextureAsync(entry, CancellationToken.None);
                var (all, decoded) = formats.GetValueOrDefault(texture.Format);
                formats[texture.Format] = (all + 1, decoded + (texture.Decoded ? 1 : 0));
                swizzled += texture.Note?.Contains("swizzled", StringComparison.Ordinal) == true ? 1 : 0;
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
            {
                failures.Add($"{entry.Path}: {ex.Message}");
            }
        }

        foreach (var (format, (all, decoded)) in formats.OrderByDescending(pair => pair.Value.All))
        {
            output.WriteLine($"  texture {format}: {decoded} of {all} decoded");
        }

        output.WriteLine($"  {swizzled} textures were stored GS swizzled");

        int props = 0, propsTextured = 0, levels = 0, triangles = 0;
        int characters = 0, rigged = 0, charactersTextured = 0, characterTriangles = 0, bones = 0;
        var unrigged = new List<string>();
        foreach (var entry in entries.Where(entry => entry.Kind == AssetKind.Model))
        {
            try
            {
                var model = await source.ReadModelAsync(entry, CancellationToken.None);
                triangles += model.Surfaces.Sum(surface => surface.Indices.Length / 3);
                if (entry.Id.EndsWith("#level", StringComparison.Ordinal))
                {
                    levels++;
                    continue;
                }

                if (entry.Name.EndsWith(".nm40", StringComparison.OrdinalIgnoreCase))
                {
                    characters++;
                    characterTriangles += model.Surfaces.Sum(surface => surface.Indices.Length / 3);
                    if (model.Skeleton is not null && model.Skin is not null)
                    {
                        rigged++;
                        bones += model.Skeleton.Bones.Length;
                    }
                    else
                    {
                        unrigged.Add($"{entry.Path}: {model.Note}");
                    }

                    if (await source.ReadMaterialTextureAsync(entry, 0, CancellationToken.None) is not null)
                    {
                        charactersTextured++;
                    }

                    continue;
                }

                props++;
                if (model.Materials.Any(material => material.TextureIndex is not null)
                    && await source.ReadMaterialTextureAsync(entry, 0, CancellationToken.None) is not null)
                {
                    propsTextured++;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
            {
                failures.Add($"{entry.Path}: {ex.Message}");
            }
        }

        output.WriteLine($"  props {props} ({propsTextured} with a decoded texture), levels {levels}, {triangles} triangles");
        output.WriteLine($"  characters {characters} ({rigged} with a skeleton and skin, {charactersTextured} textured), {characterTriangles} triangles, {bones} bones");
        foreach (var item in unrigged.Take(30))
        {
            output.WriteLine("    no skeleton: " + item);
        }

        int clipEntries = 0, clips = 0, keyframes = 0;
        foreach (var entry in entries.Where(entry => entry.Kind == AssetKind.Animation && source.CanReadAnimation(entry)))
        {
            clipEntries++;
            try
            {
                foreach (var clip in await source.ReadAnimationsAsync(entry, CancellationToken.None))
                {
                    clips++;
                    keyframes += clip.FrameCount;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException)
            {
                failures.Add($"{entry.Path}: {ex.Message}");
            }
        }

        output.WriteLine($"  clips {clips} of {clipEntries} adat decoded, {keyframes} frames at 30 fps");
        output.WriteLine($"Done in {clock.Elapsed.TotalSeconds:F1} s, {failures.Count} failures");
        foreach (var failure in failures.Take(20))
        {
            output.WriteLine("  " + failure);
        }

        Assert.True(props > 0 && levels > 0 && characters > 0 && rigged > 0 && clips > 0);
        Assert.Empty(failures);
    }
}
