using System.Numerics;
using EliteLevel.AssetStudio.Core;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick.Tests;

public class CharacterTests
{
    [Fact]
    public void Nm40_reads_both_vertex_sizes_through_the_slot_cache_and_maps_skin_bits_to_bones()
    {
        var bytes = CharacterFixtures.Mesh();
        Assert.Equal([1, 3], Nm40Model.SkinBones(bytes));
        var mesh = Nm40Model.Read(bytes);
        Assert.Equal(1, mesh.Chains);
        Assert.Equal(4, mesh.Vertices.Length);
        Assert.Equal(2, mesh.Triangles);
        Assert.Equal([0, 1, 2, 2, 1, 3], Assert.Single(mesh.Surfaces).Indices);
        Assert.Equal(new Vec3(1, 0, 0), mesh.Vertices[1].Position);
        Assert.Equal(new Vec3(0, 0, 1), mesh.Vertices[2].Position);
        Assert.Equal(new Vec2(1, 0), mesh.Vertices[1].Uv);
        Assert.Equal(new Vec2(0, 1), mesh.Vertices[2].Uv);
        Assert.Equal(new VertexSkin(1, 3, 0, 0, 0.75f, 0.25f, 0, 0), mesh.Skin[0]);
        Assert.Equal(new VertexSkin(1, 0, 0, 0, 1, 0, 0, 0), mesh.Skin[1]);
        Assert.Equal(new VertexSkin(3, 0, 0, 0, 1, 0, 0, 0), mesh.Skin[2]);
        Assert.Equal(0.5f, mesh.Skin[3].Weight0);
        Assert.Equal(0.5f, mesh.Skin[3].Weight1);
        Assert.Equal(3, mesh.HighestBone);
    }

    [Fact]
    public void Aniz_reads_parents_bind_positions_and_clip_names()
    {
        var rig = AnizSkeleton.Read(CharacterFixtures.Rig());
        Assert.Equal([-1, 0, 1, 1], rig.Parents);
        Assert.Equal(["Hero_Wave"], rig.ClipNames);
        var skeleton = rig.ToSkeleton();
        Assert.Equal(new Vec3(1, 0, 1), skeleton.Bones[3].BindWorld);
        Assert.Equal(new Vec3(1, 0, 0), skeleton.Bones[3].BindLocal);
    }

    [Fact]
    public void Adat_clip_turns_and_moves_bones_relative_to_the_bind_pose()
    {
        var rig = AnizSkeleton.Read(CharacterFixtures.Rig());
        var clip = AdatClip.Read(CharacterFixtures.Clip(), "Hero_Wave", rig, 7);
        Assert.Equal(4, clip.Tracks.Count);
        Assert.Equal(31, clip.FrameCount);
        Assert.True(clip.Skeletal);

        var start = Pose(rig.ToSkeleton(), clip, 0);
        Assert.True(Vector3.Distance(new Vector3(1, 0, 1), start[3]) < 1e-4f);
        var end = Pose(rig.ToSkeleton(), clip, clip.FrameCount - 1);
        Assert.True(Vector3.Distance(new Vector3(1, 0, 0), end[0]) < 1e-4f);
        Assert.True(Vector3.Distance(new Vector3(1, 0, 2), end[2]) < 1e-4f);
        Assert.True(Vector3.Distance(new Vector3(1, -1, 1), end[3]) < 1e-3f, end[3].ToString());
    }

    [Fact]
    public void Amap_reads_names_and_links()
    {
        var (names, objects) = AmapFile.Read(CharacterFixtures.Table());
        Assert.Equal("Hero", names[CharacterFixtures.HeroName]);
        Assert.Equal(CharacterFixtures.MeshHash, objects[CharacterFixtures.HeroName].Get(AmapFile.MeshKey));
        Assert.Equal(CharacterFixtures.ClipHash, objects[CharacterFixtures.WaveName].Get(AmapFile.AnimKey));
    }

    [Fact]
    public void Swizzled_textures_follow_the_layout_word()
    {
        var palette = new byte[1024];
        for (var i = 0; i < 256; i++)
        {
            palette[i * 4] = (byte)i;
            palette[(i * 4) + 3] = 0x80;
        }

        var linear = new byte[32 * 32];
        for (var i = 0; i < linear.Length; i++)
        {
            linear[i] = (byte)(i * 7);
        }

        // Swizzle by inverting the reader's map, then mark the texture as stored swizzled.
        var stored = new byte[linear.Length];
        var probe = new byte[linear.Length];
        for (var at = 0; at < stored.Length; at++)
        {
            Array.Clear(probe);
            probe[at] = 1;
            var index = Array.IndexOf(PbTexture.Unswizzle8(probe, 32, 32), (byte)1);
            stored[at] = linear[index];
        }

        var bytes = PbTexture.Build(32, 32, 4, palette, stored);
        bytes[0x58] = 0;
        var texture = PbTexture.Read(bytes, "t");
        Assert.Contains("swizzled", texture.Note);
        for (var i = 0; i < linear.Length; i++)
        {
            Assert.Equal(PbTexture.Csm1(linear[i]), texture.Rgba![i * 4]);
        }

        Assert.False(PbTexture.IsSwizzled(bytes, 128, 32, 8));
        Assert.True(PbTexture.IsSwizzled(bytes, 64, 32, 8));
        Assert.False(PbTexture.IsSwizzled(bytes, 128, 64, 4));
        Assert.True(PbTexture.IsSwizzled(bytes, 128, 128, 4));
    }

    [Fact]
    public async Task Disc_links_characters_to_skeletons_clips_and_textures_by_name()
    {
        var root = Path.Combine(Path.GetTempPath(), "egas-spiderwick", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "WW", "WADS"));
        try
        {
            File.WriteAllBytes(Path.Combine(root, "WW", "WADS", "HERO.ZWD"), ZlibWrapper.Wrap(CharacterFixtures.Archive(), "SFZC"));
            await using var mount = await MountedSource.OpenAsync(root, CancellationToken.None);
            await using var source = (SpiderwickSource)await new SpiderwickPlugin().OpenAsync(mount.Files, CancellationToken.None);
            var entries = new List<AssetEntry>();
            await foreach (var entry in source.EnumerateAsync(CancellationToken.None))
            {
                entries.Add(entry);
            }

            Assert.Equal(1, source.LinkedCharacters);
            Assert.Equal(1, source.LinkedClips);
            var character = Assert.Single(entries, entry => entry.Name == "Hero.nm40");
            Assert.Equal(AssetKind.Model, character.Kind);
            Assert.Single(entries, entry => entry.Name == "Hero.aniz");
            Assert.Single(entries, entry => entry.Name == "Hero_tex.pb");
            var clipEntry = Assert.Single(entries, entry => entry.Name == "Hero_Wave.adat");

            var model = await source.ReadModelAsync(character, CancellationToken.None);
            Assert.NotNull(model.Skeleton);
            Assert.Equal(4, model.Skeleton!.Bones.Length);
            Assert.Equal(4, model.Skin!.Length);
            Assert.Equal(new Vec3(0, 1, 0), model.Vertices[2].Position); // game Z-up becomes Y-up
            Assert.Equal(new Vec2(0, 1), model.Vertices[2].Uv);
            Assert.Equal(new Vec3(1, 1, 0), model.Skeleton.Bones[3].BindWorld);
            Assert.Equal(0, model.Materials[0].TextureIndex);
            Assert.NotNull(await source.ReadMaterialTextureAsync(character, 0, CancellationToken.None));

            Assert.True(source.CanReadAnimation(clipEntry));
            var clip = Assert.Single(await source.ReadAnimationsAsync(clipEntry, CancellationToken.None));
            Assert.Equal("Hero_Wave", clip.Name);
            Assert.Equal(model.Skeleton.Bones.Length, clip.Tracks.Count);
            var end = Pose(model.Skeleton, clip, clip.FrameCount - 1);
            Assert.True(Vector3.Distance(new Vector3(1, 1, 1), end[3]) < 1e-3f, end[3].ToString());

            // The character's own skeleton picks its clips, and a clip finds the character that wears it.
            var matched = Assert.Single((await source.FindClipsForModelAsync(character, CancellationToken.None))!);
            Assert.Equal(clipEntry.Id, matched.Entry.Id);
            Assert.True(matched.Own);
            var wearer = await source.FindModelForClipAsync(clipEntry, CancellationToken.None);
            Assert.Equal(character.Id, wearer!.Model!.Id);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>The host's posing: identity bind rotations, local = rotation × translation.</summary>
    private static Vector3[] Pose(Skeleton skeleton, AnimationClip clip, int frame)
    {
        var worlds = new Matrix4x4[skeleton.Bones.Length];
        for (var i = 0; i < worlds.Length; i++)
        {
            var bone = skeleton.Bones[i];
            var sample = clip.Tracks[i].Samples[frame];
            var offset = sample.Translation is { } t ? new Vector3(t.X, t.Y, t.Z) : new Vector3(bone.BindLocal.X, bone.BindLocal.Y, bone.BindLocal.Z);
            var local = Matrix4x4.CreateFromQuaternion(new Quaternion(sample.Rotation.X, sample.Rotation.Y, sample.Rotation.Z, sample.Rotation.W)) * Matrix4x4.CreateTranslation(offset);
            worlds[i] = bone.Parent >= 0 ? local * worlds[bone.Parent] : local;
        }

        return worlds.Select(world => world.Translation).ToArray();
    }
}
