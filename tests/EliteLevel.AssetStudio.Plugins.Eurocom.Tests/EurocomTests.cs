using EliteLevel.AssetStudio.Core;
using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Eurocom.Tests;

public class FileListTests
{
    [Fact]
    public void V7_unscrambles_names_and_reads_payloads()
    {
        var list = FileList.Read(Fixtures.FileListBin());
        var data = Fixtures.FileListData();
        Assert.Equal(7, list.Version);
        Assert.Equal(0, list.LastDataFile);
        Assert.Equal(3, list.Files.Count);
        Assert.Equal("x:\\fixture\\binary\\_bin_pc\\one.edb", list.Files[0].Path);
        Assert.Equal("x:\\fixture\\sound\\two.sfx", list.Files[1].Path);
        Assert.Equal("x:\\fixture\\albert\\hashcodes.h", list.Files[2].Path);
        Assert.Equal("4544422D5041594C", Convert.ToHexString(data.AsSpan((int)list.Files[0].Offset, 8)));
        Assert.Equal(45, (int)list.Files[0].Length);
        Assert.Equal(64, (int)list.Files[1].Length);
    }

    [Fact]
    public void Published_v7_vector_unscrambles_to_the_known_path()
    {
        byte[] stored =
        [
            0xC3, 0x86, 0xA9, 0xB5, 0xB5, 0xBF, 0xC3, 0xB5, 0xB8, 0xB0, 0xB7, 0xBF, 0xC5, 0xB9,
            0xCB, 0xD3, 0xB7, 0xBB, 0xBF, 0xC7, 0xCD, 0xBF, 0xD1, 0xC5, 0xBF, 0xD1, 0xDC, 0xC5,
            0xD0, 0xD6, 0xDD, 0xD9, 0xCD, 0xD6, 0x9B, 0xD3, 0xD3, 0xD2, 0x71
        ];
        Assert.Equal("x:\\gforce\\binary\\_bin_pc\\mw_intobj.edb", Names.DecodeName(stored, 353, 7));
    }

    [Fact]
    public void Scramble_round_trips_and_v10_uses_its_own_add()
    {
        var random = new Random(11);
        for (var index = 0; index < 8; index++)
        {
            var plain = new byte[24];
            random.NextBytes(plain);
            for (var i = 0; i < plain.Length - 1; i++)
            {
                if (plain[i] == 0)
                {
                    plain[i] = 1;
                }
            }

            plain[^1] = 0;
            var stored = plain.ToArray();
            Names.ScrambleV7(stored, index);
            Names.UnscrambleV7(stored, index);
            Assert.Equal(plain, stored);
        }

        var v10 = "x:\\fixture\\clip.edb\0"u8.ToArray();
        var scrambled = v10.ToArray();
        for (var j = 0; j < scrambled.Length; j++)
        {
            scrambled[j] = unchecked((byte)(scrambled[j] + 0x6a + 4 * 2 + 4 * j));
        }

        Assert.Equal("x:\\fixture\\clip.edb", Names.DecodeName(scrambled, 2, 10));
    }
}

public class EdbTests
{
    [Fact]
    public void Edb_member_length_uses_header_file_size_when_the_tail_follows()
    {
        var head = new byte[0x18];
        "MOEG"u8.CopyTo(head);
        BitConverter.TryWriteBytes(head.AsSpan(0x14), 0x3000u);
        Assert.Equal(0x3000, EurocomSource.MemberLength(head, 0x1000, 0x5000));
        Assert.Equal(0x1000, EurocomSource.MemberLength(head, 0x1000, 0x2000));
        Assert.Equal(0x40, EurocomSource.MemberLength("MUSX\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0"u8, 0x40, 0x5000));
    }

    [Fact]
    public void Strips_keep_flag_0x10_as_collision_and_double_vertex_colour()
    {
        var edb = EdbFile.Read(Fixtures.StripEdb(), GameProfile.Awe);
        var mesh = Assert.Single(edb.Models);
        var drawn = Assert.Single(mesh.Surfaces, surface => !surface.Collision);
        var collision = Assert.Single(mesh.Surfaces, surface => surface.Collision);
        Assert.Equal(3, drawn.Indices.Length);
        Assert.Equal([2, 1, 0], drawn.Indices);
        Assert.Equal(6, collision.Indices.Length);
        Assert.Equal(3, mesh.Materials[drawn.MaterialIndex].TextureIndex);
        var neutral = mesh.Vertices[0].Color;
        Assert.Equal(1f, neutral.X, 3);
        Assert.Equal(0f, neutral.Y, 3);
        Assert.Equal(0f, neutral.Z, 3);
        Assert.Equal(1f, neutral.W, 3);
        var grey = mesh.Vertices[1].Color;
        Assert.Equal(1f, grey.X, 3);
        Assert.Equal(1f, grey.Y, 3);
        Assert.Equal(1f, grey.Z, 3);
        Assert.InRange(mesh.Vertices[1].Color.W, 0.50f, 0.51f);
    }

    [Fact]
    public void Ice_Age_2_keeps_the_older_v252_vertex_and_does_not_skip_0x10()
    {
        var bytes = OlderLayout();
        var awe = EdbFile.Read(bytes, GameProfile.Awe);
        var ice = EdbFile.Read(bytes, GameProfile.IceAge2);
        Assert.Equal(0.5f, awe.Models[0].Vertices[0].Uv.X, 3);
        Assert.Equal(0.25f, ice.Models[0].Vertices[0].Uv.X, 3);
        Assert.DoesNotContain(awe.Models[0].Surfaces, surface => !surface.Collision);
        Assert.Single(ice.Models[0].Surfaces, surface => !surface.Collision);
        Assert.Equal(1f, awe.Models[0].Vertices[0].Color.X, 3);
        Assert.Equal(128f / 255f, ice.Models[0].Vertices[0].Color.X, 3);
    }

    [Fact]
    public void Textures_decode_bgra_and_navmesh_and_instance_are_models()
    {
        var texture = Assert.Single(EdbFile.Read(Fixtures.TextureEdb(), GameProfile.Awe).Textures);
        Assert.True(texture.Decoded);
        Assert.Equal([255, 0, 0, 255], texture.Rgba![..4]);
        Assert.Equal([0, 255, 0, 255], texture.Rgba[4..8]);
        var models = EdbFile.Read(Fixtures.NavAndInstanceEdb(), GameProfile.Awe).Models;
        Assert.Equal(2, models.Count);
        Assert.Equal("Navmesh.", models[0].Note);
        Assert.Equal([0, 1, 2, 0, 2, 3], models[0].Surfaces[0].Indices);
        Assert.Equal(BlendMode.Additive, models[1].Materials[0].Blend);
        Assert.Equal(3f, models[1].Vertices[1].Position.X, 3);
    }

    [Fact]
    public void Bsp_stops_at_positive_children_when_a_leaf_index_is_large_and_negative()
    {
        var map = Assert.Single(EdbFile.Read(Fixtures.MapEdb(), GameProfile.Awe).Maps);
        Assert.Equal(2, map.NodeCount);
        Assert.Equal(3, map.ZoneLeafCount);
    }

    [Fact]
    public void Skin_reads_the_chain_the_palette_and_the_top_weights()
    {
        var model = Assert.Single(EdbFile.Read(Fixtures.SkinEdb(), GameProfile.Awe).Models);
        Assert.NotNull(model.Skeleton);
        Assert.Equal([-1, 0, 1], model.Skeleton!.Bones.Select(bone => bone.Parent).ToArray());
        Assert.Equal(1f, model.Skeleton.Bones[1].BindWorld.Y, 3);
        Assert.Equal(2f, model.Skeleton.Bones[2].BindWorld.Y, 3);
        Assert.Equal([(0f, 0f, 0f), (1f, 0f, 0f), (0f, 2f, 0f)], model.Vertices.Select(vertex => (vertex.Position.X, vertex.Position.Y, vertex.Position.Z)).ToArray());
        var skin = model.Skin!;
        Assert.Equal(0, skin[0].Joint0);
        Assert.Equal(1f, skin[0].Weight0, 3);
        Assert.Equal(0, skin[1].Joint0);
        Assert.Equal(1, skin[1].Joint1);
        Assert.Equal(0.75f, skin[1].Weight0, 3);
        Assert.Equal(0.25f, skin[1].Weight1, 3);
        Assert.Equal(2, skin[2].Joint0);
    }

    [Fact]
    public void Animation_matches_direct_evaluation_including_negative_w_and_seek_tables()
    {
        var bytes = Fixtures.AnimEdb();
        var entries = AnimationDecoder.Entries(bytes);
        Assert.Equal(2, entries.Count);
        var first = AnimationDecoder.Decode(bytes, entries[0]);
        var negative = first.Rotations[0][1];
        Assert.True(negative.W < 0);
        Near(0f, negative.X);
        Near(0.3f, negative.Y);
        Near(-0.2f, negative.Z);
        Near(0.1f, first.Translations[0][0]!.Value.X);
        Near(0.5f, first.Translations[0][0]!.Value.Z);
        Near(0.85f, first.Translations[3][0]!.Value.X);
        Near(2f, first.Translations[3][0]!.Value.Z);
        Near(0.15f, first.Rotations[3][0].X);
        Assert.Null(first.Translations[0][1]);

        var second = AnimationDecoder.Decode(bytes, entries[1]);
        Assert.Equal(3, second.SeekEntriesChecked);
        Assert.Equal(2, second.Chunks);
        var time = 128f / 200f;
        var fifth = time * time * time * time * time;
        Near(0.2f - 0.1f * fifth, second.Rotations[128][0].X);

        var corrupt = bytes.ToArray();
        var motion = entries[0].MotionOffset;
        corrupt[motion + 2] = (byte)(corrupt[motion + 2] + 1);
        Assert.Throws<InvalidDataException>(() => AnimationDecoder.Decode(corrupt, entries[0]));
    }

    [Fact]
    public void Polynomial_sampler_agrees_with_random_masks()
    {
        var random = new Random(4);
        for (var trial = 0; trial < 30; trial++)
        {
            var coefficients = new float[6];
            var mask = random.Next(1, 64);
            for (var bit = 0; bit < 6; bit++)
            {
                if (((mask >> bit) & 1) != 0)
                {
                    coefficients[bit] = (random.NextSingle() - 0.5f) * 0.2f;
                }
            }

            var time = random.NextSingle();
            var direct = 0f;
            var power = 1f;
            for (var bit = 0; bit < 6; bit++)
            {
                direct += coefficients[bit] * power;
                power *= time;
            }

            Near(direct, Polynomial.Evaluate(coefficients, time));
        }
    }

    [Fact]
    public async Task A_disc_folder_lists_unscrambled_files_and_decoded_assets()
    {
        var root = Path.Combine(Path.GetTempPath(), "egas-eurocom", Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data");
        Directory.CreateDirectory(data);
        var (bin, blob) = Packed(Fixtures.SkinEdb());
        await File.WriteAllBytesAsync(Path.Combine(data, "Filelist.bin"), bin);
        await File.WriteAllBytesAsync(Path.Combine(data, "Filelist.000"), blob);
        await File.WriteAllBytesAsync(Path.Combine(root, "At Worlds End.exe"), "synthetic"u8.ToArray());
        await using var session = await StudioSession.OpenAsync(root, new StudioOptions { SettingsPath = Path.Combine(root, "settings.json") });
        Assert.Equal("elitelevel.eurocom", session.Detection.Winner!.Manifest.Id);
        Assert.Contains(session.Index.Entries, entry => entry.Path.Contains("one.edb", StringComparison.OrdinalIgnoreCase));
        var modelEntry = session.Index.Entries.First(entry => entry.Kind == AssetKind.Model);
        var model = await ((IModelReader)session.Source!).ReadModelAsync(modelEntry, CancellationToken.None);
        Assert.Equal(3, model.Skeleton!.Bones.Length);
        var raw = session.Index.Entries.First(entry => entry.Name == "one.edb");
        await using var stream = await session.OpenRawAsync(raw, CancellationToken.None);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        Assert.Equal(Fixtures.SkinEdb(), copy.ToArray());
    }

    [Fact]
    public async Task Audio_and_video_headers_match_the_fixtures_without_decoding_dat4()
    {
        var musx = EurocomAudio.ReadMusx(Fixtures.Musx());
        Assert.Equal(10, musx.Version);
        Assert.Equal(22050, musx.SampleRate);
        Assert.Equal(1, musx.Channels);
        Assert.Equal(0x1000, musx.DataSize);
        var bank = EurocomAudio.ReadBank(Fixtures.Bank());
        Assert.Equal(["SFX_FIXTURE_ONE", "SFX_FIXTURE_TWO"], bank.Sounds.Select(sound => sound.Name).ToArray());
        Assert.Equal([0x0A000001u], bank.Sounds[0].Elements);
        Assert.Equal(2, bank.Waves.Length);
        Assert.Equal(512u, bank.Waves[0].Size);
        var root = Path.Combine(Path.GetTempPath(), "egas-eurocom-audio", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        await File.WriteAllBytesAsync(Path.Combine(root, "bank.sfx"), Fixtures.Bank());
        await File.WriteAllBytesAsync(Path.Combine(root, "stream.sfx"), Fixtures.Musx());
        await File.WriteAllBytesAsync(Path.Combine(root, "clip.edb"), Fixtures.AnimEdb());
        await using var session = await StudioSession.OpenAsync(root, new StudioOptions { SettingsPath = Path.Combine(root, "settings.json") });
        Assert.Contains(session.Index.Entries, entry => entry.Name == "SFX_FIXTURE_ONE");
        Assert.Contains(session.Index.Entries, entry => entry.Tags.Contains("dat4-not-decoded") && entry.Name == "stream.sfx");
        var movie = EurocomVideo.ReadMjp(Fixtures.Movie());
        Assert.Equal(3, movie.Frames);
        Assert.Equal(16, movie.Width);
        Assert.Equal(5427u, movie.Unknown);
        Assert.Equal(0xFF, Fixtures.Movie()[movie.JpegFrames[0].Offset]);
    }

    private static (byte[] Bin, byte[] Data) Packed(byte[] edb)
    {
        var payloads = new List<byte[]> { edb, Enumerable.Range(0, 64).Select(i => (byte)i).ToArray(), "#define HT_File_Fixture 0x01000003\n"u8.ToArray() };
        var data = new MemoryStream();
        var addresses = new List<uint>();
        foreach (var payload in payloads)
        {
            addresses.Add((uint)data.Length);
            data.Write(payload);
            data.Write(new byte[(int)((-data.Length) & 0x7FF)]);
        }

        var info = new MemoryStream();
        var hashes = new uint[] { 0x01000001, 0x01000002, 0x01000003 };
        var versions = new uint[] { 252, 10, 0 };
        var paths = new[]
        {
            "x:\\fixture\\binary\\_bin_pc\\one.edb\0"u8.ToArray(),
            "x:\\fixture\\sound\\two.sfx\0"u8.ToArray(),
            "x:\\fixture\\albert\\hashcodes.h\0"u8.ToArray()
        };
        for (var i = 0; i < payloads.Count; i++)
        {
            Write(info, (uint)payloads[i].Length);
            Write(info, hashes[i]);
            Write(info, versions[i]);
            Write(info, 0);
            Write(info, 1);
            Write(info, addresses[i]);
            Write(info, 0);
        }

        var strings = paths.Select((path, index) =>
        {
            var copy = path.ToArray();
            Names.ScrambleV7(copy, index);
            return copy;
        }).ToArray();
        const int header = 0x14;
        var nameTable = header + (int)info.Length;
        var cursor = nameTable + 4 * strings.Length;
        var offsets = new int[strings.Length];
        for (var i = 0; i < strings.Length; i++)
        {
            offsets[i] = cursor - (nameTable + 4 * i);
            cursor += strings[i].Length;
        }

        var bin = new MemoryStream();
        Write(bin, 7);
        Write(bin, (uint)cursor);
        Write(bin, unchecked((uint)strings.Length));
        bin.Write(new byte[4]);
        Write(bin, (uint)(nameTable - 0x10));
        info.Position = 0;
        info.CopyTo(bin);
        foreach (var offset in offsets)
        {
            Write(bin, unchecked((uint)offset));
        }

        foreach (var text in strings)
        {
            bin.Write(text);
        }

        return (bin.ToArray(), data.ToArray());
    }

    private static void Write(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static byte[] OlderLayout()
    {
        var buf = new Buf();
        buf.Ensure(0x180);
        buf.Put(0, "MOEG"u8);
        buf.U32(8, 252);
        buf.U16(0x50, 1);
        buf.I32(0x54, 0x100 - 0x54);
        const int mesh = 0x80;
        buf.U32(0x100, 0x82000002);
        buf.U32(0x108, mesh);
        buf.U32(mesh, 0x601);
        buf.U32(mesh + 0x74, 1);
        buf.U32(mesh + 0x78, 1);
        buf.U32(mesh + 0x80, 3);
        const int vertices = 0x120;
        const int colors = 0x150;
        const int strips = 0x140;
        const int indices = 0x160;
        buf.I32(mesh + 0x58, strips - (mesh + 0x58));
        buf.I32(mesh + 0x5C, vertices - (mesh + 0x5C));
        buf.I32(mesh + 0x60, colors - (mesh + 0x60));
        buf.I32(mesh + 0x6C, indices - (mesh + 0x6C));
        buf.F32(vertices, 1);
        buf.F32(vertices + 12, 9);
        buf.F32(vertices + 16, 0.25f);
        buf.F32(vertices + 20, 0.5f);
        buf.F32(vertices + 24, 0.5f);
        buf.F32(vertices + 28, 0.75f);
        buf.Put(colors, [0x00, 0x00, 0x80, 0xFF]);
        buf.U32(strips, 1);
        buf.U16(strips + 12, 0x10);
        buf.U16(indices, 0);
        buf.U16(indices + 2, 0);
        buf.U16(indices + 4, 0);
        return buf.ToArray();
    }

    private static void Near(float expected, float actual) => Assert.True(MathF.Abs(expected - actual) < 1e-4f, $"{actual} != {expected}");
}
