using System.Text.Json;
using System.Text.Json.Serialization;

namespace EliteLevel.AssetStudio.Core;

public sealed class PluginManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string ApiVersion { get; set; } = "";
    public string Author { get; set; } = "";
    public string License { get; set; } = "";
    public string Assembly { get; set; } = "";
    public string EntryType { get; set; } = "";
    public string Game { get; set; } = "";
    public string Engine { get; set; } = "";
    public string Distribution { get; set; } = "community";
    public List<string> Platforms { get; set; } = [];
    public List<string> Capabilities { get; set; } = [];
    public List<DetectRule> Detect { get; set; } = [];

    [JsonIgnore]
    public string Directory { get; set; } = "";

    [JsonIgnore]
    public bool FirstParty => Distribution.Equals("first-party", StringComparison.OrdinalIgnoreCase);

    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Id))
        {
            return "The manifest has no id.";
        }

        if (string.IsNullOrWhiteSpace(Assembly) || string.IsNullOrWhiteSpace(EntryType))
        {
            return "The manifest needs assembly and entryType.";
        }

        return null;
    }
}

public sealed class DetectRule
{
    public string Kind { get; set; } = "";
    public string? Platform { get; set; }
    [JsonConverter(typeof(StringOrArrayConverter))]
    public List<string>? Match { get; set; }

    [JsonConverter(typeof(StringOrArrayConverter))]
    public List<string>? Glob { get; set; }
    public int Offset { get; set; }
    public string? Bytes { get; set; }
    public bool AnyEndian { get; set; }
    public int Score { get; set; }
}

public sealed class StringOrArrayConverter : JsonConverter<List<string>?>
{
    public override List<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return [reader.GetString() ?? ""];
        }

        if (reader.TokenType != JsonTokenType.StartArray)
        {
            return [];
        }

        var values = new List<string>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            values.Add(reader.GetString() ?? "");
        }

        return values;
    }

    public override void Write(Utf8JsonWriter writer, List<string>? value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var item in value ?? [])
        {
            writer.WriteStringValue(item);
        }

        writer.WriteEndArray();
    }
}

public static class PluginCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static IReadOnlyList<string> DiscoverRoots(StudioOptions options)
    {
        if (options.PluginRoots is { Count: > 0 })
        {
            return options.PluginRoots;
        }

        var roots = new List<string>();
        var extra = Environment.GetEnvironmentVariable("EGAS_PLUGINS");
        if (!string.IsNullOrWhiteSpace(extra))
        {
            roots.Add(extra);
        }

        roots.Add(Path.Combine(AppContext.BaseDirectory, "plugins"));
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++)
        {
            var candidate = Path.Combine(dir.FullName, "plugins");
            if (Directory.Exists(candidate))
            {
                roots.Add(candidate);
            }

            dir = dir.Parent;
        }

        return roots;
    }

    public static IReadOnlyList<PluginManifest> Load(StudioOptions options)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var manifests = new List<PluginManifest>();
        foreach (var root in DiscoverRoots(options))
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            IEnumerable<string> files;
            var direct = Path.Combine(root, "plugin.json");
            if (File.Exists(direct))
            {
                files = [direct];
            }
            else
            {
                files = Directory.EnumerateFiles(root, "plugin.json", SearchOption.AllDirectories);
            }

            foreach (var file in files)
            {
                var full = Path.GetFullPath(file);
                if (!seen.Add(full))
                {
                    continue;
                }

                PluginManifest? manifest;
                try
                {
                    manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(full), JsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (manifest is null || manifest.Validate() is not null)
                {
                    continue;
                }

                manifest.Directory = Path.GetDirectoryName(full) ?? "";
                if (manifests.Any(existing => existing.Id.Equals(manifest.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                manifests.Add(manifest);
            }
        }

        return manifests;
    }

    public static bool IsEnabled(PluginManifest manifest, StudioSettings settings)
    {
        if (manifest.FirstParty)
        {
            return true;
        }

        return settings.EnabledCommunityPlugins.Any(id => id.Equals(manifest.Id, StringComparison.OrdinalIgnoreCase));
    }

    public static bool ApiSupported(string apiVersion)
    {
        var text = apiVersion.Trim();
        if (text.Count(ch => ch == '.') == 1)
        {
            text += ".0";
        }

        if (!Version.TryParse(text, out var version))
        {
            return false;
        }

        return version.Major == 0 && version.Minor <= 1;
    }

    public static string? ResolveAssembly(PluginManifest manifest)
    {
        var beside = Path.Combine(manifest.Directory, manifest.Assembly);
        if (File.Exists(beside))
        {
            return beside;
        }

        var bin = Path.Combine(manifest.Directory, "bin");
        if (!Directory.Exists(bin))
        {
            return null;
        }

        return Directory.EnumerateFiles(bin, manifest.Assembly, SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }
}
