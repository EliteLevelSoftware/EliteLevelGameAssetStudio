using System.Globalization;
using System.Text.Json;
using EliteLevel.AssetStudio.Core;
using EliteLevel.AssetStudio.PluginApi;
using EliteLevel.AssetStudio.Plugins.Diablo3;
using EliteLevel.Disc.Core;

namespace EliteLevel.AssetStudio.Cli;

public static class CliHost
{
    private static readonly AsyncLocal<string?> KeysPath = new();

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            stdout.WriteLine(Usage);
            return args.Length == 0 ? ExitCodes.Usage : ExitCodes.Ok;
        }

        KeysPath.Value = null;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] != "--keys")
            {
                continue;
            }

            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                return Fail(stderr, ExitCodes.Usage, "--keys needs the path to your prod.keys, or to a folder that holds it.");
            }

            KeysPath.Value = args[i + 1];
        }

        try
        {
            return args[0] switch
            {
                "detect" => Detect(args, stdout, stderr),
                "info" => Info(args, stdout, stderr),
                "list" => List(args, stdout, stderr),
                "export" => Export(args, stdout, stderr),
                "render" => Render(args, stdout, stderr),
                "hash" => Hash(args, stdout, stderr),
                "plugins" => Plugins(args, stdout, stderr),
                "d3" => D3(args, stdout, stderr),
                _ => Fail(stderr, ExitCodes.Usage, $"Unknown command '{args[0]}'.")
            };
        }
        catch (KeysNotFoundException ex)
        {
            return Fail(stderr, ExitCodes.KeysRequired, ex.Message);
        }
        catch (KeysRequiredException ex)
        {
            return Fail(stderr, ExitCodes.KeysRequired, ex.Message);
        }
        catch (FileNotFoundException ex)
        {
            return Fail(stderr, ExitCodes.Unreadable, ex.Message);
        }
        catch (DiscFormatException ex)
        {
            return Fail(stderr, ExitCodes.Unreadable, ex.Message);
        }
        catch (PluginFailedException ex)
        {
            return Fail(stderr, ExitCodes.Usage, ex.Message);
        }
        catch (InvalidDataException ex)
        {
            return Fail(stderr, ExitCodes.Unreadable, ex.Message);
        }
    }

    private const string Usage = """
        Options for every command that opens a path: [--keys <prod.keys or folder>]  your own Switch keys (also EGAS_KEYS, Settings, or ~/.switch/prod.keys)
        egas detect <path> [--json] [--plugin <id>]
        egas info <path> [--json] [--plugin <id>]
        egas list <path> [--kind raw|container|model|texture|animation|audio|map|text|table] [--pattern <glob>] [--json] [--plugin <id>]
        egas export <path> --out <dir> [--format raw|gltf] [--clips same|matching|none] [--kind ...] [--pattern <glob>] [--skip-existing] [--include-protected] [--json]
        egas render <path> --out <dir> [--pattern <glob>] [--kind model|texture|animation] [--size 1280x720] [--clip <name>] [--frame <n>] [--yaw <deg>] [--pitch <deg>] [--skeleton] [--wireframe] [--collision] [--no-textures] [--limit <n>]
        egas hash <path> [--algo sha256] [--pattern <glob>] [--json]
        egas plugins list | enable <id> | disable <id>
        egas d3 toc|prefetch <path> [--json]
        egas d3 powers|strings|lua <path>
        """;

    private static int Detect(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryPath(args, stderr, out var path, out var json, out var plugin))
        {
            return ExitCodes.Usage;
        }

        using var session = Open(path, plugin);
        WriteDetection(stdout, session, json);
        if (session.Detection.Ambiguous)
        {
            return ExitCodes.Usage;
        }

        return session.PluginBacked ? ExitCodes.Ok : ExitCodes.NoPlugin;
    }

    private static int Info(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryPath(args, stderr, out var path, out var json, out var plugin))
        {
            return ExitCodes.Usage;
        }

        using var session = Open(path, plugin);
        var payload = new
        {
            source = session.Mount.Files.SourceName,
            format = session.Mount.Files.FormatId,
            platform = session.Detection.Platform,
            titleId = session.Detection.TitleId,
            volume = session.Detection.VolumeLabel,
            game = session.Detection.Winner?.Manifest.Game,
            engine = session.Detection.Winner?.Manifest.Engine,
            plugin = PluginObject(session),
            assets = session.Index.Entries.Count,
            summary = session.Detection.Summary
        };
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(payload, StudioJson.Options));
        }
        else
        {
            stdout.WriteLine($"{payload.source}  {payload.format}  {payload.platform ?? "unknown"}");
            stdout.WriteLine($"Title ID  {payload.titleId ?? "-"}");
            stdout.WriteLine($"Game      {payload.game ?? "-"}");
            stdout.WriteLine($"Engine    {payload.engine ?? "-"}");
            stdout.WriteLine($"Plugin    {payload.plugin?.name ?? "-"} {payload.plugin?.version}");
            stdout.WriteLine($"Assets    {payload.assets}");
            stdout.WriteLine(payload.summary);
        }

        return session.PluginBacked ? ExitCodes.Ok : ExitCodes.NoPlugin;
    }

    private static int List(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryPath(args, stderr, out var path, out var json, out var plugin))
        {
            return ExitCodes.Usage;
        }

        if (!sessionNeeded(args, stderr, out var kind, out var pattern))
        {
            return ExitCodes.Usage;
        }

        using var session = Open(path, plugin);
        if (!session.PluginBacked)
        {
            stderr.WriteLine(session.Detection.Summary);
            return ExitCodes.NoPlugin;
        }

        var rows = session.Index.Search(null, kind, pattern);
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(rows.Select(Row), StudioJson.Options));
        }
        else
        {
            foreach (var row in rows)
            {
                stdout.WriteLine($"{row.Kind,-12} {row.Size,12}  {row.Path}");
            }
        }

        return ExitCodes.Ok;
    }

    private static int Export(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryPath(args, stderr, out var path, out var json, out var plugin))
        {
            return ExitCodes.Usage;
        }

        string? outDir = null;
        string format = "raw";
        var clips = "same";
        var skip = false;
        var includeProtected = false;
        AssetKind? kind = null;
        string? pattern = null;
        for (var i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--out" when i + 1 < args.Length:
                    outDir = args[++i];
                    break;
                case "--format" when i + 1 < args.Length:
                    format = args[++i];
                    break;
                case "--clips" when i + 1 < args.Length:
                    clips = args[++i];
                    if (clips is not ("same" or "matching" or "none"))
                    {
                        return Fail(stderr, ExitCodes.Usage, "--clips is same, matching or none.");
                    }

                    break;
                case "--kind" when i + 1 < args.Length:
                    if (!TryKind(args[++i], out kind))
                    {
                        return Fail(stderr, ExitCodes.Usage, "Unknown --kind.");
                    }
                    break;
                case "--pattern" when i + 1 < args.Length:
                    pattern = args[++i];
                    break;
                case "--skip-existing":
                    skip = true;
                    break;
                case "--include-protected":
                    includeProtected = true;
                    break;
                case "--all":
                case "--json":
                case "--plugin":
                    if (args[i] == "--plugin")
                    {
                        i++;
                    }
                    break;
                default:
                    return Fail(stderr, ExitCodes.Usage, $"Unknown option '{args[i]}'.");
            }
        }

        if (string.IsNullOrWhiteSpace(outDir))
        {
            return Fail(stderr, ExitCodes.Usage, "export needs --out.");
        }

        var gltf = format.Equals("gltf", StringComparison.OrdinalIgnoreCase) || format.Equals("glb", StringComparison.OrdinalIgnoreCase);
        if (!gltf && !format.Equals("raw", StringComparison.OrdinalIgnoreCase))
        {
            return Fail(stderr, ExitCodes.Usage, "--format is raw or gltf.");
        }

        using var session = Open(path, plugin);
        if (!session.PluginBacked || session.Source is null)
        {
            stderr.WriteLine(session.Detection.Summary);
            return ExitCodes.NoPlugin;
        }

        var rows = session.Index.Search(null, kind, pattern);
        if (gltf)
        {
            return RenderCommands.ExportGltf(session, rows, outDir, clips, skip, stdout);
        }

        var result = RawExport.WriteAsync(session.Source, rows, outDir, skip, includeProtected, CancellationToken.None)
            .GetAwaiter().GetResult();
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(result, StudioJson.Options));
        }
        else
        {
            stdout.WriteLine($"Wrote {result.Written}, skipped {result.Skipped}, protected {result.ProtectedSkipped}, {result.Bytes} bytes.");
        }

        return ExitCodes.Ok;
    }

    private static int Render(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryPath(args, stderr, out var path, out _, out var plugin))
        {
            return ExitCodes.Usage;
        }

        string? outDir = null;
        string? pattern = null;
        AssetKind? kind = null;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--out" && i + 1 < args.Length)
            {
                outDir = args[++i];
            }
            else if (args[i] == "--pattern" && i + 1 < args.Length)
            {
                pattern = args[++i];
            }
            else if (args[i] == "--kind" && i + 1 < args.Length && !TryKind(args[++i], out kind))
            {
                return Fail(stderr, ExitCodes.Usage, "Unknown --kind.");
            }
        }

        if (string.IsNullOrWhiteSpace(outDir))
        {
            return Fail(stderr, ExitCodes.Usage, "render needs --out.");
        }

        using var session = Open(path, plugin);
        if (!session.PluginBacked || session.Source is null)
        {
            stderr.WriteLine(session.Detection.Summary);
            return ExitCodes.NoPlugin;
        }

        return RenderCommands.Render(session, session.Index.Search(null, kind, pattern), outDir, args, stdout, stderr);
    }

    private static int Hash(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryPath(args, stderr, out var path, out var json, out var plugin))
        {
            return ExitCodes.Usage;
        }

        var algo = "sha256";
        string? pattern = null;
        for (var i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--algo" when i + 1 < args.Length:
                    algo = args[++i];
                    break;
                case "--pattern" when i + 1 < args.Length:
                    pattern = args[++i];
                    break;
                case "--json":
                case "--plugin":
                    if (args[i] == "--plugin")
                    {
                        i++;
                    }
                    break;
                default:
                    return Fail(stderr, ExitCodes.Usage, $"Unknown option '{args[i]}'.");
            }
        }

        if (!algo.Equals("sha256", StringComparison.OrdinalIgnoreCase))
        {
            return Fail(stderr, ExitCodes.Usage, "This version hashes with sha256.");
        }

        using var session = Open(path, plugin);
        if (!session.PluginBacked)
        {
            stderr.WriteLine(session.Detection.Summary);
            return ExitCodes.NoPlugin;
        }

        var rows = new List<object>();
        if (File.Exists(path) && pattern is null)
        {
            using var stream = File.OpenRead(path);
            var hash = ContentHash.Sha256Async(stream, CancellationToken.None).GetAwaiter().GetResult();
            rows.Add(new { path, sha256 = hash });
        }
        else
        {
            foreach (var entry in session.Index.Search(null, null, pattern))
            {
                using var stream = session.OpenRawAsync(entry, CancellationToken.None).GetAwaiter().GetResult();
                var hash = ContentHash.Sha256Async(stream, CancellationToken.None).GetAwaiter().GetResult();
                rows.Add(new { path = entry.Path, sha256 = hash });
            }
        }

        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new { algorithm = "sha256", entries = rows }, StudioJson.Options));
        }
        else
        {
            foreach (var row in rows)
            {
                var element = JsonSerializer.SerializeToElement(row);
                stdout.WriteLine($"{element.GetProperty("sha256").GetString()}  {element.GetProperty("path").GetString()}");
            }
        }

        return ExitCodes.Ok;
    }

    private static int Plugins(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length < 2)
        {
            return Fail(stderr, ExitCodes.Usage, "plugins needs list, enable, or disable.");
        }

        var settings = LoadSettings();
        var options = Options(null);
        var manifests = PluginCatalog.Load(new StudioOptions { PluginRoots = null, SettingsPath = options.SettingsPath });
        switch (args[1])
        {
            case "list":
                foreach (var manifest in manifests)
                {
                    var enabled = PluginCatalog.IsEnabled(manifest, settings);
                    var api = PluginCatalog.ApiSupported(manifest.ApiVersion) ? manifest.ApiVersion : manifest.ApiVersion + " needs a newer EliteLevel Game Asset Studio";
                    stdout.WriteLine($"{manifest.Id}  {manifest.Version}  {(enabled ? "enabled" : "disabled")}  {manifest.Distribution}  api {api}");
                }
                return ExitCodes.Ok;
            case "enable" when args.Length >= 3:
                if (!settings.EnabledCommunityPlugins.Contains(args[2], StringComparer.OrdinalIgnoreCase))
                {
                    settings.EnabledCommunityPlugins.Add(args[2]);
                }
                settings.Save(options.SettingsPath!);
                stdout.WriteLine($"Enabled {args[2]}.");
                return ExitCodes.Ok;
            case "disable" when args.Length >= 3:
                settings.EnabledCommunityPlugins.RemoveAll(id => id.Equals(args[2], StringComparison.OrdinalIgnoreCase));
                settings.Save(options.SettingsPath!);
                stdout.WriteLine($"Disabled {args[2]}.");
                return ExitCodes.Ok;
            default:
                return Fail(stderr, ExitCodes.Usage, "plugins needs list, enable <id>, or disable <id>.");
        }
    }

    private static int D3(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length < 3)
        {
            return Fail(stderr, ExitCodes.Usage, "egas d3 needs toc, prefetch, powers, strings, or lua, then a path.");
        }

        var command = args[1];
        if (command is "powers" or "strings" or "lua")
        {
            return Fail(stderr, ExitCodes.Usage, $"egas d3 {command} is not in version 0.1. TOC and Prefetch are available.");
        }

        if (command is not ("toc" or "prefetch"))
        {
            return Fail(stderr, ExitCodes.Usage, $"Unknown d3 command '{command}'.");
        }

        var json = args.Contains("--json");
        var path = args[2];
        if (path.StartsWith('-'))
        {
            return Fail(stderr, ExitCodes.Usage, "egas d3 needs a path.");
        }

        using var session = Open(path, PluginId(args));
        if (!session.PluginBacked || session.Source is null)
        {
            stderr.WriteLine(session.Detection.Summary);
            return ExitCodes.NoPlugin;
        }

        if (command == "toc")
        {
            var tables = session.Index.Entries.Where(entry => entry.Name.EndsWith("TOC.dat", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (tables.Length == 0)
            {
                return Fail(stderr, ExitCodes.Unreadable, "No TOC file was found in this source.");
            }

            var parsed = new List<object>();
            foreach (var table in tables)
            {
                using var stream = session.Source.OpenRawAsync(table, CancellationToken.None).GetAwaiter().GetResult();
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                var entries = CoreToc.Parse(copy.ToArray());
                var endian = CoreToc.TrySegmentedEndian(copy.ToArray(), out var big) ? (big ? "big" : "little") : "flat-be";
                parsed.Add(new { path = table.Path, endian, count = entries.Count, entries });
                if (!json)
                {
                    stdout.WriteLine($"{table.Path}  {endian}  {entries.Count}");
                    foreach (var entry in entries)
                    {
                        stdout.WriteLine($"{entry.GroupId,4} {entry.SnoId,8}  {entry.GroupName,-16} {entry.Name}");
                    }
                }
            }

            if (json)
            {
                stdout.WriteLine(JsonSerializer.Serialize(parsed, StudioJson.Options));
            }

            return ExitCodes.Ok;
        }

        var prefetch = session.Index.Entries.FirstOrDefault(entry => entry.Name.Equals("Prefetch.dat", StringComparison.OrdinalIgnoreCase));
        if (prefetch is null)
        {
            return Fail(stderr, ExitCodes.Unreadable, "No Prefetch.dat was found in this source.");
        }

        using (var stream = session.Source.OpenRawAsync(prefetch, CancellationToken.None).GetAwaiter().GetResult())
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            var graph = Prefetch.Parse(copy.ToArray());
            if (json)
            {
                stdout.WriteLine(JsonSerializer.Serialize(new
                {
                    path = prefetch.Path,
                    endian = graph.BigEndian ? "big" : "little",
                    parents = graph.Parents.Count,
                    graph.Parents
                }, StudioJson.Options));
            }
            else
            {
                stdout.WriteLine($"{prefetch.Path}  {(graph.BigEndian ? "big" : "little")}  {graph.Parents.Count} parents");
                foreach (var parent in graph.Parents)
                {
                    stdout.WriteLine($"{parent.GroupId,4} {parent.SnoId,8}  {parent.Deps.Count} deps");
                }
            }
        }

        return ExitCodes.Ok;
    }

    private static StudioSession Open(string path, string? plugin)
    {
        var session = StudioSession.OpenAsync(path, Options(plugin)).GetAwaiter().GetResult();
        if (!session.PluginBacked && session.KeysNotice is not null)
        {
            var message = session.KeysNotice;
            session.Dispose();
            throw new KeysRequiredException(message);
        }

        return session;
    }

    private static StudioOptions Options(string? plugin) => new()
    {
        PluginId = plugin,
        KeysPath = KeysPath.Value,
        SettingsPath = Environment.GetEnvironmentVariable("EGAS_SETTINGS") ?? StudioSettings.DefaultPath()
    };

    private static StudioSettings LoadSettings() => StudioSettings.Load(Options(null).SettingsPath!);

    private static bool TryPath(string[] args, TextWriter stderr, out string path, out bool json, out string? plugin)
    {
        path = "";
        json = args.Contains("--json");
        plugin = PluginId(args);
        if (args.Length < 2 || args[1].StartsWith('-'))
        {
            stderr.WriteLine("That command needs a path.");
            return false;
        }

        path = args[1];
        return true;
    }

    private static string? PluginId(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--plugin")
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static bool sessionNeeded(string[] args, TextWriter stderr, out AssetKind? kind, out string? pattern)
    {
        kind = null;
        pattern = null;
        for (var i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--kind" when i + 1 < args.Length:
                    if (!TryKind(args[++i], out kind))
                    {
                        stderr.WriteLine("Unknown --kind.");
                        return false;
                    }
                    break;
                case "--pattern" when i + 1 < args.Length:
                    pattern = args[++i];
                    break;
                case "--json":
                case "--plugin":
                    if (args[i] == "--plugin")
                    {
                        i++;
                    }
                    break;
            }
        }

        return true;
    }

    private static bool TryKind(string text, out AssetKind? kind)
    {
        if (Enum.TryParse<AssetKind>(text, ignoreCase: true, out var parsed))
        {
            kind = parsed;
            return true;
        }

        kind = null;
        return false;
    }

    private static void WriteDetection(TextWriter stdout, StudioSession session, bool json)
    {
        if (json)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                source = session.Mount.Files.SourceName,
                platform = session.Detection.Platform,
                titleId = session.Detection.TitleId,
                game = session.Detection.Winner?.Manifest.Game,
                engine = session.Detection.Winner?.Manifest.Engine,
                plugin = PluginObject(session),
                ambiguous = session.Detection.Ambiguous,
                rules = session.Detection.Winner?.Rules.Select(rule => new { rule.Kind, rule.Detail, rule.Score })
                    ?? session.Detection.Contenders.SelectMany(item => item.Rules).Select(rule => new { rule.Kind, rule.Detail, rule.Score }),
                summary = session.Detection.Summary
            }, StudioJson.Options));
            return;
        }

        stdout.WriteLine(session.Detection.Summary);
        if (session.Detection.Winner is not null)
        {
            foreach (var rule in session.Detection.Winner.Rules)
            {
                stdout.WriteLine($"  {rule.Kind}  {rule.Detail}  +{rule.Score}");
            }
        }
    }

    private static PluginDto? PluginObject(StudioSession session)
    {
        var manifest = session.Detection.Winner?.Manifest;
        return manifest is null ? null : new PluginDto(manifest.Id, manifest.Name, manifest.Version);
    }

    private static object Row(AssetEntry entry) => new
    {
        entry.Id,
        entry.Path,
        entry.Name,
        kind = entry.Kind.ToString().ToLower(CultureInfo.InvariantCulture),
        entry.Size,
        entry.ContainerPath
    };

    private static int Fail(TextWriter stderr, int code, string message)
    {
        stderr.WriteLine(message);
        return code;
    }

    private sealed record PluginDto(string id, string name, string version);
}
