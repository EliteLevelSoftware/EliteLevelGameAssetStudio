using EliteLevel.AssetStudio.Core;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick.Tests;

public class SpiderwickTests
{
    [Fact]
    public void Zlib_wrapper_round_trips_and_reads_only_the_prefix_it_needs()
    {
        var payload = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
        var wrapped = ZlibWrapper.Wrap(payload, "SFZC");
        Assert.True(ZlibWrapper.IsWrapped(wrapped));
        Assert.Equal(payload, ZlibWrapper.Inflate(new MemoryStream(wrapped)));
        var prefix = ZlibWrapper.InflatePrefix(new MemoryStream(wrapped), 16, out var total);
        Assert.Equal(5000, total);
        Assert.Equal(payload[..16], prefix);
    }

    [Fact]
    public void Awad_lists_hashes_types_and_sizes_from_the_gaps()
    {
        var archive = Fixtures.Archive();
        var entries = AwadArchive.ReadEntries(archive.AsSpan(0, AwadArchive.TocSize(3)), archive.Length);
        Assert.Equal(3, entries.Count);
        Assert.Equal(0x11111111u, entries[0].NameHash);
        Assert.Equal(AssetTypes.Texture, entries[0].TypeHash);
        Assert.Equal(AssetTypes.Prop, entries[1].TypeHash);
        Assert.True(entries[0].Size >= Fixtures.Texture8().Length);
        Assert.Equal(archive.Length, entries[2].Offset + entries[2].Size);
        Assert.True(PbTexture.IsTexture(archive.AsSpan(entries[0].Offset)));
    }

    [Fact]
    public void Eight_bit_texture_undoes_csm1_and_doubles_ps2_alpha()
    {
        var texture = PbTexture.Read(Fixtures.Texture8(), "t");
        Assert.True(texture.Decoded);
        Assert.Equal((4, 2), (texture.Width, texture.Height));
        int[] expected = [0, 8, 16, 24, 1, 9, 17, 255];
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], texture.Rgba![i * 4]);
            Assert.Equal(255 - expected[i], texture.Rgba![(i * 4) + 1]);
            Assert.Equal(255, texture.Rgba![(i * 4) + 3]);
        }
    }

    [Fact]
    public void Four_bit_texture_reads_the_low_nibble_first()
    {
        var texture = PbTexture.Read(Fixtures.Texture4(), "t");
        Assert.True(texture.Decoded);
        Assert.Equal([0x10, 0x20, 0x30, 0xF0], Enumerable.Range(0, 4).Select(i => (int)texture.Rgba![i * 4]).ToArray());
    }

    [Fact]
    public void Compressed_texture_decodes_the_ipu_stream()
    {
        var texture = PbTexture.Read(CharacterFixtures.CompressedTexture(), "t");
        Assert.True(texture.Decoded);
        Assert.Contains("IPU", texture.Note);
        var rgba = texture.Rgba!;
        int Luma(int x, int y) => rgba[((y * 16) + x) * 4];

        // The horizontal coefficient changes the picture across the row and not down it.
        Assert.True(Luma(0, 0) - Luma(7, 0) > 10);
        Assert.InRange(Math.Abs(Luma(0, 0) - Luma(0, 7)), 0, 1);
        Assert.InRange(Luma(4, 12), 195, 205);
        Assert.Equal(255, rgba[3]);

        // Macroblocks run down the columns, so the second (black, transparent) one is below the first.
        Assert.Equal(0, rgba[(((24 * 16) + 8) * 4) + 3]);
    }

    [Fact]
    public void Format_zero_texture_with_full_size_pixels_is_plain_rgba()
    {
        var pixels = new byte[16 * 16 * 4];
        pixels[0] = 10;
        pixels[3] = 0x80;
        var texture = PbTexture.Read(PbTexture.Build(16, 16, 0, [], pixels), "t");
        Assert.True(texture.Decoded);
        Assert.Equal("RGBA32", texture.Format);
        Assert.Equal(10, texture.Rgba![0]);
        Assert.Equal(255, texture.Rgba[3]);
    }

    [Fact]
    public void Compressed_texture_that_is_cut_short_fails_cleanly()
    {
        var bytes = PbTexture.Build(32, 32, 0, [], [0x45, 0x00]);
        Assert.Throws<InvalidDataException>(() => PbTexture.Read(bytes, "t"));
    }

    [Fact]
    public void Prop_expands_quantised_positions_and_skips_the_reflection_pass()
    {
        var (model, texture) = PspbModel.Read(Fixtures.Prop(), "prop");
        Assert.NotNull(texture);
        Assert.Equal(4, model.Vertices.Length);
        var surface = Assert.Single(model.Surfaces);
        Assert.Equal(6, surface.Indices.Length);
        Assert.Equal(new Vec3(-1, 0, 2), model.Vertices[0].Position);
        Assert.Equal(new Vec3(1, 4, 2), model.Vertices[3].Position);
        Assert.Equal(new Vec2(1, 1), model.Vertices[3].Uv);
        Assert.Equal(0, model.Materials[0].TextureIndex);
        Assert.Contains("1 reflection-pass", model.Note);
    }

    [Fact]
    public void Level_reads_world_batches_with_colours_and_strip_restarts()
    {
        var world = Fixtures.World();
        var model = PswWorld.ReadLevel(world, "level");
        Assert.Equal(5, model.Vertices.Length);
        Assert.Equal(3, Assert.Single(model.Surfaces).Indices.Length);
        Assert.Equal(0.5f, model.Vertices[0].Color.X);
        Assert.Single(PswWorld.FindTextures(world));
    }

    [Fact]
    public void Vif_reader_stops_at_words_it_does_not_know()
    {
        var chain = new Fixtures.Vif().Gif(3).Code(0x3F).ToArray();
        var batches = VifMesh.ReadBatches(chain, 0, chain.Length, out var stop);
        Assert.Single(batches);
        Assert.Equal(chain.Length - 4, stop);
    }

    [Fact]
    public void System_cnf_gives_the_ps2_title_id()
    {
        var cnf = "BOOT2 = cdrom0:\\SLUS_217.16;1\r\nVER = 1.00\r\nVMODE = NTSC\r\n"u8.ToArray();
        var title = TitleMetadata.ReadTitleId(new MemoryStream(cnf), "SYSTEM.CNF");
        Assert.Equal("SLUS-21716", title);
        Assert.Equal("ps2", TitleMetadata.PlatformFromTitleId(title!));
        Assert.Null(TitleMetadata.ReadTitleId(new MemoryStream("BOOT = cdrom:\\SLUS_000.01;1"u8.ToArray()), "SYSTEM.CNF"));
    }

    [Fact]
    public async Task Disc_folder_lists_archives_members_levels_and_loose_files()
    {
        var root = Path.Combine(Path.GetTempPath(), "egas-spiderwick", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "WW", "WADS"));
        Directory.CreateDirectory(Path.Combine(root, "WW", "WORLDS"));
        Directory.CreateDirectory(Path.Combine(root, "US", "AUDIO"));
        try
        {
            File.WriteAllBytes(Path.Combine(root, "WW", "WADS", "TEST.ZWD"), ZlibWrapper.Wrap(Fixtures.Archive(), "SFZC"));
            File.WriteAllBytes(Path.Combine(root, "WW", "WORLDS", "LEVEL.PSW"), ZlibWrapper.Wrap(Fixtures.World(), "ZLIB"));
            File.WriteAllBytes(Path.Combine(root, "US", "AUDIO", "A.SEG"), "seg\0ps2\0"u8.ToArray());
            File.WriteAllText(Path.Combine(root, "SYSTEM.CNF"), "BOOT2 = cdrom0:\\SLUS_217.16;1\r\n");

            await using var mount = await MountedSource.OpenAsync(root, CancellationToken.None);
            Assert.Equal("SLUS-21716", mount.TitleId);
            await using var source = (SpiderwickSource)await new SpiderwickPlugin().OpenAsync(mount.Files, CancellationToken.None);
            var entries = new List<AssetEntry>();
            await foreach (var entry in source.EnumerateAsync(CancellationToken.None))
            {
                entries.Add(entry);
            }

            var archive = Assert.Single(entries, entry => entry.Name == "TEST.ZWD");
            Assert.Equal(AssetKind.Container, archive.Kind);
            Assert.True(source.CanRead(archive));
            var members = new List<AssetEntry>();
            await foreach (var member in source.ListAsync(archive, CancellationToken.None))
            {
                members.Add(member);
            }

            Assert.Equal(3, members.Count);
            var texture = Assert.Single(members, entry => entry.Kind == AssetKind.Texture);
            Assert.Equal("11111111.pb", texture.Name);
            Assert.True((await source.ReadTextureAsync(texture, CancellationToken.None)).Decoded);
            var prop = Assert.Single(members, entry => entry.Kind == AssetKind.Model);
            var model = await source.ReadModelAsync(prop, CancellationToken.None);
            Assert.Equal(2, model.Surfaces[0].Indices.Length / 3);
            Assert.NotNull(await source.ReadMaterialTextureAsync(prop, 0, CancellationToken.None));

            var level = Assert.Single(entries, entry => entry.Name == "level.level");
            Assert.Equal(1, (await source.ReadModelAsync(level, CancellationToken.None)).Surfaces[0].Indices.Length / 3);
            Assert.Single(entries, entry => entry.Kind == AssetKind.Texture && entry.ContainerPath == level.ContainerPath);
            Assert.Equal(AssetKind.Audio, Assert.Single(entries, entry => entry.Name == "A.SEG").Kind);

            await using var raw = await source.OpenRawAsync(archive, CancellationToken.None);
            Assert.Equal(Fixtures.Archive().Length, raw.Length);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
