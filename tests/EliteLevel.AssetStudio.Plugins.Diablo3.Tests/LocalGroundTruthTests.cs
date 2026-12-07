using EliteLevel.AssetStudio.Core;
using EliteLevel.AssetStudio.PluginApi;
using Xunit.Abstractions;

using EliteLevel.AssetStudio.Tests;

namespace EliteLevel.AssetStudio.Plugins.Diablo3.Tests;

/// <summary>
/// Runs only when EGAS_D3_SOURCES lists local Diablo III console sources (disc images or folders, separated by ';').
/// Reads the user's own files read-only; no game bytes are stored in the repository.
/// </summary>
public class LocalGroundTruthTests(ITestOutputHelper output)
{
    private const int Sample = 400;

    public static TheoryData<string> Sources()
    {
        var data = new TheoryData<string>();
        foreach (var path in (Environment.GetEnvironmentVariable("EGAS_D3_SOURCES") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            data.Add(path.Trim());
        }

        if (data.Count == 0)
        {
            data.Add("");
        }

        return data;
    }

    [LocalTheory("EGAS_D3_SOURCES", "one or more Diablo III console disc images or folders (separate with ;)")]
    [MemberData(nameof(Sources))]
    [Trait("Category", "local")]
    public async Task Console_models_and_textures_decode(string path)
    {
        if (string.IsNullOrEmpty(path) || !(File.Exists(path) || Directory.Exists(path)))
        {
            return;
        }

        await using var mount = await MountedSource.OpenAsync(path, CancellationToken.None);
        await using var source = (Diablo3Source)await new Diablo3Plugin().OpenAsync(mount.Files, CancellationToken.None);
        var entries = new List<AssetEntry>();
        await foreach (var entry in source.EnumerateAsync(CancellationToken.None))
        {
            entries.Add(entry);
        }

        output.WriteLine(path);
        foreach (var group in entries.GroupBy(entry => entry.Kind).OrderBy(group => group.Key))
        {
            output.WriteLine($"  {group.Key}: {group.Count()}");
        }

        var models = Spread(entries.Where(entry => entry.Kind == AssetKind.Model).ToList());
        var textures = Spread(entries.Where(entry => entry.Kind == AssetKind.Texture).ToList());
        Assert.NotEmpty(models);
        Assert.NotEmpty(textures);

        var failures = new Dictionary<string, int>();
        var examples = new Dictionary<string, string>();
        int modelsRead = 0, withTexture = 0;
        foreach (var entry in models)
        {
            try
            {
                var model = await source.ReadModelAsync(entry, CancellationToken.None);
                modelsRead++;
                var index = model.Materials.Select(material => material.TextureIndex).OfType<int>().FirstOrDefault(-1);
                if (index >= 0 && await source.ReadMaterialTextureAsync(entry, index, CancellationToken.None) is { Decoded: true })
                {
                    withTexture++;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                failures[ex.Message] = failures.GetValueOrDefault(ex.Message) + 1;
                examples.TryAdd(ex.Message, entry.Path);
            }
        }

        var texturesRead = 0;
        foreach (var entry in textures)
        {
            TextureAsset texture;
            try
            {
                texture = await source.ReadTextureAsync(entry, CancellationToken.None);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                failures[ex.Message] = failures.GetValueOrDefault(ex.Message) + 1;
                examples.TryAdd(ex.Message, entry.Path);
                continue;
            }

            if (texture.Decoded)
            {
                texturesRead++;
            }
            else
            {
                var reason = texture.Format + ": " + texture.Note;
                failures[reason] = failures.GetValueOrDefault(reason) + 1;
                examples.TryAdd(reason, entry.Path);
            }
        }

        output.WriteLine($"  models {modelsRead}/{models.Count} (with a diffuse texture {withTexture}), textures {texturesRead}/{textures.Count}");
        foreach (var (reason, count) in failures.OrderByDescending(pair => pair.Value))
        {
            output.WriteLine($"  x{count}: {reason}  e.g. {examples.GetValueOrDefault(reason)}");
        }

        Assert.True(modelsRead >= models.Count * 0.9, $"Only {modelsRead} of {models.Count} sampled models decoded.");
        Assert.True(texturesRead >= textures.Count * 0.9, $"Only {texturesRead} of {textures.Count} sampled textures decoded.");
    }

    /// <summary>An evenly spread sample, so a run covers every archive without reading all of them.</summary>
    private static List<AssetEntry> Spread(List<AssetEntry> all) =>
        all.Count <= Sample ? all : Enumerable.Range(0, Sample).Select(i => all[(int)((long)i * all.Count / Sample)]).ToList();
}
