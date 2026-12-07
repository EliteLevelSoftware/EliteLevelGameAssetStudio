using System.Text;
using EliteLevel.AssetStudio.Core;
using EliteLevel.AssetStudio.PluginApi;
using EliteLevel.AssetStudio.Plugins.Diablo3;
using EliteLevel.AssetStudio.TestPlugin;

namespace EliteLevel.AssetStudio.Core.Tests;

public class FormatTests
{
    [Theory]
    [InlineData(6, true)]
    [InlineData(7, false)]
    [InlineData(7, true)]
    public void Cpk_round_trips_version_and_endian(int version, bool big)
    {
        var files = new (string, byte[])[]
        {
            ("Dir\\A.txt", Encoding.ASCII.GetBytes("alpha-asset")),
            ("Dir\\B.bin", Encoding.ASCII.GetBytes(new string('b', 40))),
            ("Empty.dat", [])
        };
        var bytes = SyntheticArchives.Cpk(files, version, big);
        using var archive = CpkArchive.Open(new MemoryStream(bytes));
        Assert.Equal(version, archive.Header.Version);
        Assert.Equal(big, archive.Header.BigEndian);
        Assert.Equal(files.Length, archive.Entries.Count);
        foreach (var (name, data) in files)
        {
            var entry = archive.Find(name);
            Assert.NotNull(entry);
            Assert.Equal(data, archive.Read(entry));
        }
    }

    [Fact]
    public void Cpk_reads_a_multi_sector_payload_and_an_encrypted_chunk()
    {
        var random = new byte[20_000];
        new Random(3).NextBytes(random);
        var plain = SyntheticArchives.Cpk([("Audio.bin", random)], 6, true);
        using (var archive = CpkArchive.Open(new MemoryStream(plain)))
        {
            Assert.True(archive.CompSectorCount > 1);
            Assert.Equal(random, archive.Read(archive.Find("Audio.bin")!));
        }

        var encrypted = SyntheticArchives.Cpk([("Audio.bin", random)], 7, false, encrypt: true);
        using var locked = CpkArchive.Open(new MemoryStream(encrypted));
        Assert.Equal(random, locked.Read(locked.Find("Audio.bin")!));
    }

    [Fact]
    public void Flat_toc_reads_big_endian_records()
    {
        var bytes = SyntheticArchives.FlatToc([(1, 7, "Actor7"), (29, 11, "Power11")]);
        var entries = CoreToc.Parse(bytes);
        Assert.Equal("Actor", entries[0].GroupName);
        Assert.Equal("Actor7", entries[0].Name);
        Assert.Equal("Power", entries[1].GroupName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Segmented_toc_detects_endian_including_the_header_that_broke_little_endian_only_readers(bool big)
    {
        var bytes = SyntheticArchives.SegmentedToc(big, [(1, 7, "Actor7")]);
        Assert.True(CoreToc.TrySegmentedEndian(bytes, out var detected));
        Assert.Equal(big, detected);
        var entries = CoreToc.Parse(bytes);
        Assert.Equal((1, 7, "Actor7"), (entries[0].GroupId, entries[0].SnoId, entries[0].Name));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Prefetch_detects_both_endians(bool big)
    {
        var bytes = big
            ? SyntheticArchives.Prefetch(true, (8, 3), (6, 9))
            : SyntheticArchives.LittlePrefetchThatRejectsBigEndian();
        var graph = Prefetch.Parse(bytes);
        Assert.Equal(big, graph.BigEndian);
        Assert.Single(graph.Parents);
        Assert.Equal(6, graph.Parents[0].Deps[0].GroupId);
    }

    [Fact]
    public void Content_hash_is_sha256()
    {
        Assert.Equal("15e2b0d3c33891ebb0f1ef609ec419420c20e320ce94c65fbc8c3312448eb225", ContentHash.Sha256("123456789"u8));
    }
}

public class HostTests
{
    [Fact]
    public void Title_id_beats_a_higher_signature_score_and_detection_does_not_need_the_assembly()
    {
        var title = Manifest("title.plugin", "titleId", 10);
        var signature = Manifest("magic.plugin", "magic", 90);
        var vfs = new MemFs("sample.cpk", [0xA1, 0xB2, 0xC3, 0xD4]);
        var report = Detector.Detect(vfs, "BLUS31188", [title, signature]);
        Assert.Equal("title.plugin", report.Winner?.Manifest.Id);
        Assert.True(report.Winner!.TitleMatched);
    }

    [Fact]
    public void Two_equal_scores_are_ambiguous()
    {
        var left = Manifest("a.plugin", "path", 40);
        var right = Manifest("b.plugin", "path", 40);
        var vfs = new MemFs("CoreTOC.dat", []);
        var report = Detector.Detect(vfs, null, [left, right]);
        Assert.True(report.Ambiguous);
        Assert.Null(report.Winner);
    }

    [Fact]
    public async Task Folder_with_a_synthetic_cpk_and_param_sfo_loads_the_diablo_plugin()
    {
        var root = NewFolder();
        var usr = Path.Combine(root, "PS3_GAME", "USRDIR");
        Directory.CreateDirectory(usr);
        var payload = Encoding.ASCII.GetBytes("relic");
        await File.WriteAllBytesAsync(Path.Combine(root, "PS3_GAME", "PARAM.SFO"), SyntheticArchives.ParamSfo("BLUS31188"));
        await File.WriteAllBytesAsync(Path.Combine(usr, "Core.cpk"), SyntheticArchives.Cpk([("Items\\Relic.bin", payload)], 6, true));
        await File.WriteAllBytesAsync(Path.Combine(usr, "CoreTOC.dat"), SyntheticArchives.FlatToc([(1, 4, "Relic")]));
        await using var session = await StudioSession.OpenAsync(root, new StudioOptions { SettingsPath = Path.Combine(root, "settings.json") });
        Assert.True(session.PluginBacked);
        Assert.Equal("ps3", session.Detection.Platform);
        Assert.Equal("BLUS31188", session.Detection.TitleId);
        Assert.Equal("elitelevel.diablo3", session.Detection.Winner!.Manifest.Id);
        var member = session.Index.Entries.Single(entry => entry.Name == "Relic.bin");
        await using var stream = await session.OpenRawAsync(member, CancellationToken.None);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        Assert.Equal(payload, copy.ToArray());
        var exported = Path.Combine(root, "out");
        var result = await RawExport.WriteAsync(session.Source!, [member], exported, false, false, CancellationToken.None);
        Assert.Equal(1, result.Written);
        Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(exported, "PS3_GAME", "USRDIR", "Core.cpk", "Items", "Relic.bin")));
    }

    [Fact]
    public async Task A_plain_pc_install_folder_is_opened_for_the_plugin_to_decide()
    {
        var root = NewFolder();
        var payload = Encoding.ASCII.GetBytes("pc-install");
        await File.WriteAllBytesAsync(Path.Combine(root, "CoreData.cpk"), SyntheticArchives.Cpk([("Items\\Relic.bin", payload)], 7, false));
        await using var session = await StudioSession.OpenAsync(root, new StudioOptions { SettingsPath = Path.Combine(root, "settings.json") });
        Assert.True(session.PluginBacked);
        Assert.Equal("elitelevel.diablo3", session.Detection.Winner!.Manifest.Id);
        Assert.Contains(session.Index.Entries, entry => entry.Name == "Relic.bin");
    }

    [Fact]
    public async Task No_plugin_match_keeps_a_file_index_and_a_community_plugin_stays_disabled()
    {
        var root = NewFolder();
        await File.WriteAllTextAsync(Path.Combine(root, "readme.txt"), "notes");
        var settings = Path.Combine(root, "settings.json");
        await using var session = await StudioSession.OpenAsync(root, new StudioOptions { SettingsPath = settings });
        Assert.False(session.PluginBacked);
        Assert.Contains(session.Index.Entries, entry => entry.Name == "readme.txt");

        var pluginRoot = WritePlugin(root, "elitelevel.test.empty", "EmptyPlugin", "community", "path", 80);
        await using var ignored = await StudioSession.OpenAsync(root, new StudioOptions
        {
            SettingsPath = settings,
            PluginRoots = [pluginRoot]
        });
        Assert.False(ignored.PluginBacked);
        var store = StudioSettings.Load(settings);
        store.EnabledCommunityPlugins.Add("elitelevel.test.empty");
        store.Save(settings);
        await File.WriteAllBytesAsync(Path.Combine(root, "Core.cpk"), SyntheticArchives.Cpk([("A.bin", [1, 2, 3])], 6, true));
        await using var enabled = await StudioSession.OpenAsync(root, new StudioOptions
        {
            SettingsPath = settings,
            PluginRoots = [pluginRoot]
        });
        Assert.True(enabled.PluginBacked);
        Assert.Equal("elitelevel.test.empty", enabled.Detection.Winner!.Manifest.Id);
    }

    [Fact]
    public async Task A_throwing_plugin_is_reported_and_a_hang_is_timed_out()
    {
        var root = NewFolder();
        await File.WriteAllBytesAsync(Path.Combine(root, "Core.cpk"), SyntheticArchives.Cpk([("A.bin", [9])], 6, true));
        var settings = Path.Combine(root, "settings.json");
        var throwing = WritePlugin(root, "elitelevel.test.throw", "ThrowPlugin", "first-party", "magic", 60);
        var error = await Assert.ThrowsAsync<PluginFailedException>(() => StudioSession.OpenAsync(root, new StudioOptions
        {
            SettingsPath = settings,
            PluginRoots = [throwing]
        }));
        Assert.Contains("synthetic failure", error.Message);

        var hanging = WritePlugin(root, "elitelevel.test.hang", "HangPlugin", "first-party", "magic", 60);
        var timeout = await Assert.ThrowsAsync<PluginFailedException>(() => StudioSession.OpenAsync(root, new StudioOptions
        {
            SettingsPath = settings,
            PluginRoots = [hanging],
            PluginTimeout = TimeSpan.FromMilliseconds(200)
        }));
        Assert.Contains("timed out", timeout.Message);
    }

    [Fact]
    public void An_unsupported_api_is_refused_before_the_image_is_read()
    {
        var manifest = Manifest("future.plugin", "path", 40);
        manifest.ApiVersion = "2.0";
        manifest.Directory = NewFolder();
        File.WriteAllText(Path.Combine(manifest.Directory, "plugin.json"), "{}");
        var error = Assert.Throws<PluginFailedException>(() => LoadedPlugin.Load(manifest));
        Assert.Contains("newer EliteLevel Game Asset Studio", error.Message);
    }

    [Fact]
    public void Search_ranks_a_name_above_a_path_fragment()
    {
        var index = new AssetIndex(
        [
            new AssetEntry("1", "audio/reliquary.snd", "other.snd", AssetKind.Raw, 4, null, []),
            new AssetEntry("2", "items/other.bin", "Reliquary.bin", AssetKind.Raw, 4, null, ["cpk"])
        ]);
        var hits = index.Search("Reliquary", null, null);
        Assert.Equal("Reliquary.bin", hits[0].Name);
        Assert.Equal("Reliquary.bin", index.Search("quary", AssetKind.Raw, null)[0].Name);
    }

    private static PluginManifest Manifest(string id, string kind, int score)
    {
        var rule = new DetectRule { Kind = kind, Score = score };
        if (kind == "titleId")
        {
            rule.Platform = "ps3";
            rule.Match = ["BLUS31188"];
        }
        else if (kind == "magic")
        {
            rule.Glob = ["**/*.cpk"];
            rule.Bytes = "A1B2C3D4";
            rule.AnyEndian = true;
            rule.Offset = 0;
        }
        else
        {
            rule.Glob = ["**/CoreTOC.dat", "**/*.cpk"];
        }

        return new PluginManifest
        {
            Id = id,
            Name = id,
            Version = "0.1.0",
            ApiVersion = "0.1",
            Assembly = "missing.dll",
            EntryType = "Missing.Type",
            Distribution = "first-party",
            Game = "Diablo III",
            Engine = "Blizzard (D3)",
            Detect = [rule]
        };
    }

    private static string WritePlugin(string root, string id, string type, string distribution, string kind, int score)
    {
        var directory = Path.Combine(root, "plugins", id);
        Directory.CreateDirectory(directory);
        var dll = typeof(EmptyPlugin).Assembly.Location;
        File.Copy(dll, Path.Combine(directory, Path.GetFileName(dll)), true);
        var rule = kind == "magic"
            ? """{"kind":"magic","glob":["**/*.cpk"],"offset":0,"bytes":"A1B2C3D4","anyEndian":true,"score":60}"""
            : """{"kind":"path","glob":["**/*.cpk","**/*.txt"],"score":80}""";
        File.WriteAllText(Path.Combine(directory, "plugin.json"), $$"""
            {
              "id": "{{id}}",
              "name": "{{id}}",
              "version": "0.1.0",
              "apiVersion": "0.1",
              "author": "Test",
              "license": "MIT",
              "distribution": "{{distribution}}",
              "assembly": "{{Path.GetFileName(dll)}}",
              "entryType": "EliteLevel.AssetStudio.TestPlugin.{{type}}",
              "game": "Test",
              "engine": "Test",
              "detect": [ {{rule}} ]
            }
            """);
        _ = score;
        return directory;
    }

    private static string NewFolder()
    {
        var path = Path.Combine(Path.GetTempPath(), "egas-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class MemFs : IVirtualFileSystem
    {
        public MemFs(string name, byte[] bytes)
        {
            Root = new MemFile(name, bytes);
        }

        public string SourceName => "sample";
        public string? Platform => "ps3";
        public string? VolumeLabel => "SAMPLE";
        public string FormatId => "folder";
        public IVirtualFile Root { get; }
    }

    private sealed class MemFile : IVirtualFile
    {
        private readonly byte[] _bytes;

        public MemFile(string name, byte[] bytes)
        {
            Name = name;
            FullPath = name;
            _bytes = bytes;
            Size = bytes.Length;
        }

        public string Name { get; }
        public string FullPath { get; }
        public bool IsDirectory => false;
        public long Size { get; }
        public bool IsProtected => false;
        public IReadOnlyList<IVirtualFile> Children => [];
        public Stream OpenRead() => new MemoryStream(_bytes, writable: false);
    }
}
