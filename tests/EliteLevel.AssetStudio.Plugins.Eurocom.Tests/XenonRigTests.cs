using System.Buffers.Binary;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Eurocom.Tests;

/// <summary>Synthetic Xbox 360 skins, skinned entities and clips (no game bytes).</summary>
public class XenonRigTests
{
    private const uint Root = 0x11111111, Spine = 0x22222222, Head = 0x33333333;
    private const uint EntityHash = 0xC4000003, SkinHash = 0xC5000004, ClipHash = 0xC6000005;

    [Fact]
    public void Edl_prefix_decode_stops_at_the_limit()
    {
        var block = new byte[12 + 8];
        "EDL"u8.CopyTo(block);
        block[3] = 0x80;
        BinaryPrimitives.WriteInt32BigEndian(block.AsSpan(4), block.Length);
        BinaryPrimitives.WriteInt32BigEndian(block.AsSpan(8), 8);
        for (var i = 0; i < 8; i++)
        {
            block[12 + i] = (byte)(i + 1);
        }

        Assert.Equal(new byte[] { 1, 2, 3 }, Edl.Decode(block, 3));
        Assert.Equal(8, Edl.Decode(block).Length);
    }

    [Fact]
    public void Skin_reads_parents_bind_positions_hashes_and_entities()
    {
        var skin = XenonSkin.Read(Skin());
        Assert.Equal(new[] { -1, 0, 1 }, skin.Bones.Select(bone => bone.Parent));
        Assert.Equal(new[] { Root, Spine, Head }, skin.Bones.Select(bone => bone.Hash));
        Assert.Equal(new Vec3(0, 2, 0), skin.Bones[2].World);
        Assert.Equal(new Vec3(0, 1, 0), skin.Bones[2].Local);
        Assert.Equal(new[] { EntityHash }, skin.Entities);
        Assert.Equal(1, skin.IndexOf(Spine));
        Assert.Equal(-1, skin.IndexOf(0x44444444));
    }

    [Fact]
    public void Clip_decodes_raw_and_polynomial_segments_across_blocks()
    {
        var clip = XenonAnimation.Decode(Clip());
        Assert.Equal(SkinHash, clip.Info.SkinReference);
        Assert.Equal(4, clip.Info.Frames);
        Assert.Equal(30, clip.Info.FramesPerSecond);
        Assert.Equal(new[] { Spine, Root }, clip.BoneHashes);
        Assert.Equal(new[] { 1 }, clip.TranslatedBones);
        // Bone 0, rotation x: raw 0.1, 0.2 in the first block, then 0.3, 0.4 in the second.
        Assert.Equal(new[] { 0.1f, 0.2f, 0.3f, 0.4f }, clip.Rotations[0].Select(q => q.X));
        Assert.Equal(MathF.Sqrt(1 - (0.3f * 0.3f)), clip.Rotations[0][2].W, 5);
        // Bone 1, rotation x: 0.4 t with t = frame / 4.
        Assert.Equal(0.3f, clip.Rotations[1][3].X, 5);
        Assert.Equal(new Vec3(1, 2, 3), clip.Translations[0][2]);

        var retargeted = XenonAnimation.ToClip("clip", clip, 3, hash => hash == Root ? 0 : hash == Spine ? 1 : -1);
        Assert.Equal(new[] { 0, 1 }, retargeted.Tracks.Select(track => track.Bone));
        Assert.Equal(new Vec3(1, 2, 3), retargeted.Tracks[0].Samples[1].Translation);
        Assert.Null(retargeted.Tracks[1].Samples[1].Translation);
        Assert.Equal(0.2f, retargeted.Tracks[1].Samples[1].Rotation.X, 5);
    }

    [Fact]
    public void Entity_skin_maps_part_palettes_to_entity_bones()
    {
        var data = new byte[0x200];
        // Palettes for two parts: part 0 uses entity bone 2, part 1 uses bones 0 and 1.
        new byte[] { 1, 2, 2, 0, 1 }.CopyTo(data, 0x90);
        uint[] hashes = [0x01000000, 0x02000000, 0x03000000];
        for (var i = 0; i < 3; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0xA0 + (i * 8)), hashes[i]);
            data[0xA0 + (i * 8) + 7] = (byte)i;
        }

        var weightsAt = data.Length - 48;
        var indicesAt = data.Length - 16;
        Weights(data, weightsAt, 0, 1f, 0f);
        Weights(data, weightsAt, 1, 1f, 0f);
        Weights(data, weightsAt, 2, 0.5f, 0.5f);
        Weights(data, weightsAt, 3, 1f, -0.001f);
        new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0 }.CopyTo(data, indicesAt);
        XenonSubmesh[] parts = [new(1, 0, 0, 2, 0, 0), new(1, 2, 0, 2, 3, 0)];

        var skin = XenonEntity.ReadSkin(data, 4, 3, parts, 0x90);
        Assert.Equal(hashes, skin.BoneHashes);
        Assert.Equal(2, skin.Joints[0]);
        Assert.Equal(1f, skin.Weights[0]);
        Assert.Equal(new byte[] { 1, 0 }, skin.Joints.AsSpan(8, 2).ToArray());
        Assert.Equal(0.5f, skin.Weights[8]);
        Assert.Equal(0f, skin.Weights[13]);
        Assert.Equal(1f, skin.Weights[12]);
    }

    [Fact]
    public async Task Source_gives_entities_a_skeleton_weights_and_matching_clips()
    {
        var edb = XenonTests.XenonFile(
            [(0x50, 0x43000000, 0xC3000002, XenonTests.Material()), (0x58, 0x44000000, EntityHash, SkinnedEntity()),
             (0x60, 0x45000000, SkinHash, Skin()), (0x68, 0x46000000, ClipHash, Clip())],
            storedSecond: true, storeAll: true);
        var root = Path.Combine(Path.GetTempPath(), "egas-xenon-rig-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "hero_bp.edb"), edb);
            await using var mount = await Core.MountedSource.OpenAsync(root, CancellationToken.None);
            await using var source = (EurocomSource)await new EurocomPlugin().OpenAsync(mount.Files, CancellationToken.None);
            var entries = new List<AssetEntry>();
            await foreach (var entry in source.EnumerateAsync(CancellationToken.None))
            {
                entries.Add(entry);
            }

            var modelEntry = Assert.Single(entries, entry => entry.Kind == AssetKind.Model);
            var clipEntry = Assert.Single(entries, entry => entry.Kind == AssetKind.Animation);
            Assert.Contains(entries, entry => entry.Tags.Contains("skeleton"));

            var model = await source.ReadModelAsync(modelEntry, CancellationToken.None);
            Assert.NotNull(model.Skeleton);
            Assert.Equal(3, model.Skeleton!.Bones.Length);
            Assert.Equal(new Vec3(0, 1, 0), model.Skeleton.Bones[1].BindWorld);
            Assert.NotNull(model.Skin);
            Assert.Equal(0, model.Skin![0].Joint0);
            Assert.Equal(1, model.Skin[3].Joint0);
            Assert.Equal(0.75f, model.Skin[3].Weight0, 4);
            Assert.Contains("3-bone skeleton", model.Note);

            var clips = await source.FindClipsForModelAsync(modelEntry, CancellationToken.None);
            var matched = Assert.Single(clips!);
            Assert.True(matched.Own);
            Assert.Equal(4, matched.Clip.FrameCount);
            Assert.Equal(new[] { 0, 1 }, matched.Clip.Tracks.Select(track => track.Bone));

            Assert.True(source.CanReadAnimation(clipEntry));
            var own = Assert.Single(await source.ReadAnimationsAsync(clipEntry, CancellationToken.None));
            Assert.Equal(2, own.Tracks.Count);
            var wearer = await source.FindModelForClipAsync(clipEntry, CancellationToken.None);
            Assert.Equal(modelEntry.Id, wearer?.Model?.Id);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void Weights(byte[] data, int at, int vertex, float first, float second)
    {
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at + (vertex * 8)), BitConverter.HalfToUInt16Bits((Half)first));
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at + (vertex * 8) + 2), BitConverter.HalfToUInt16Bits((Half)second));
    }

    private static void Pointer(byte[] data, int field, int target) => BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(field), target - field);

    private static void Float(byte[] data, int at, float value) => BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(at), value);

    private static void U16(byte[] data, int at, int value) => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), (ushort)value);

    /// <summary>Three bones in a chain (root, spine, head) one unit apart, worn by the synthetic entity.</summary>
    internal static byte[] Skin()
    {
        var data = new byte[0x280];
        data[0] = 0xAF;
        data[3] = 0x0A;
        U16(data, 0x24, 3);
        Pointer(data, 0x2C, 0x100);
        Pointer(data, 0x30, 0x160);
        Pointer(data, 0x34, 0x1C0);
        Pointer(data, 0x38, 0x1F0);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0x48), 1);
        Pointer(data, 0x4C, 0x220);
        for (var i = 0; i < 3; i++)
        {
            Float(data, 0x100 + (i * 32) + 12, 1f);
            Float(data, 0x100 + (i * 32) + 20, i);
            Float(data, 0x160 + (i * 32) + 12, 1f);
            Float(data, 0x160 + (i * 32) + 20, i == 0 ? 0 : 1);
            U16(data, 0x1C0 + (i * 16), i - 1);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x1F8 + (i * 8)), new[] { Root, Spine, Head }[i]);
            data[0x1F8 + (i * 8) + 7] = (byte)i;
        }

        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x220 + 12), EntityHash);
        return data;
    }

    /// <summary>
    /// Two bones (spine, root, in that order) over 4 frames at 30 fps in two blocks; the root carries
    /// translation. Tracks: rotation xyz per bone, translation xyz for the root, one extra.
    /// </summary>
    internal static byte[] Clip()
    {
        var data = new byte[0x400];
        data[0] = 0xAF;
        data[3] = 0x0B;
        const int h = 0x100;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x34), SkinHash);
        Pointer(data, 0x38, h);
        Pointer(data, 0x40, 0x60);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x68), Root);
        data[0x68 + 7] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x70), Spine);
        data[0x70 + 7] = 0;
        Pointer(data, 0x48, 0x80);
        U16(data, 0x80, 1);
        U16(data, h, 2);
        U16(data, h + 2, 1);
        U16(data, h + 4, 30);
        U16(data, h + 6, 4);
        U16(data, h + 8, 3);
        const int tracks = 10;
        U16(data, h + 0x20, tracks);
        U16(data, h + 0x22, 2);
        const int words0 = 0x1B0, words1 = 0x1D0, floats0 = 0x200, floats1 = 0x300;
        var block1 = h + 0x24 + 8 + (tracks * 6);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(h + 0x24), words0 - (h + 0x24));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(h + 0x28), floats0 - (h + 0x24));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(block1), words1 - (h + 0x24));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(block1 + 4), floats1 - (h + 0x24));

        // Block 0: track 0 raw over two frames, track 3 a linear polynomial, the rest constants.
        var floatAt = 0;
        float[] constants = [0, 0, 0, 0, 0, 0, 1, 2, 3, 0];
        for (var t = 0; t < tracks; t++)
        {
            var entry = h + 0x2C + (t * 6);
            U16(data, entry, t);
            U16(data, entry + 2, floatAt);
            U16(data, entry + 4, 0xFFFF);
            switch (t)
            {
                case 0:
                    U16(data, words0, 0x0100);
                    Float(data, floats0, 0.1f);
                    Float(data, floats0 + 4, 0.2f);
                    floatAt += 2;
                    break;
                case 3:
                    U16(data, words0 + (t * 2), 0x0303);
                    Float(data, floats0 + (floatAt * 4), 0f);
                    Float(data, floats0 + (floatAt * 4) + 4, 0.4f);
                    floatAt += 2;
                    break;
                default:
                    U16(data, words0 + (t * 2), 0x0301);
                    Float(data, floats0 + (floatAt * 4), constants[t]);
                    floatAt++;
                    break;
            }

            // Block 1 resumes only track 0, after frame 1.
            var resume = block1 + 8 + (t * 6);
            U16(data, resume + 4, t == 0 ? 1 : 0xFFFF);
        }

        U16(data, words1, 0x0100);
        Float(data, floats1, 0.3f);
        Float(data, floats1 + 4, 0.4f);
        return data;
    }

    /// <summary>The XenonTests quad, skinned to two entity bones (root and spine).</summary>
    internal static byte[] SkinnedEntity()
    {
        var bytes = new byte[0x400];
        bytes[0] = 0xAF;
        bytes[3] = 0x09;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x7C), 2);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x80), 4);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x84), 6);
        foreach (var (at, value) in new[] { (0xA0, 0f), (0xA4, 0f), (0xA8, 0f), (0xB0, 1f), (0xB4, 0f), (0xB8, 1f) })
        {
            Float(bytes, at, value);
        }

        var record = new uint[] { 0x00030000, 2, 0, 0, 4, 0, 0xC3000002, 0 };
        for (var i = 0; i < record.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0xD4 + (i * 4)), record[i]);
        }

        // Entity bone table: root, spine.
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x100), Root);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x108), Spine);
        bytes[0x10F] = 1;
        ushort[] indices = [0, 1, 2, 2, 1, 3];
        for (var i = 0; i < indices.Length; i++)
        {
            U16(bytes, 0x180 + (i * 2), indices[i]);
        }

        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x20), 0x190 - 0x20);
        float[][] points = [[0, 0, 0], [1, 0, 0], [0, 1, 0], [1, 1, 0]];
        for (var i = 0; i < 4; i++)
        {
            for (var a = 0; a < 3; a++)
            {
                Float(bytes, 0x1A0 + (i * 12) + (a * 4), points[i][a]);
            }
        }

        // 48 bytes of other streams, then UVs, weights and bone indices (28 bytes a vertex after positions + 12).
        var end = 0x1A0 + 48 + 48 + 16 + 32 + 16;
        var result = bytes.AsSpan(0, end).ToArray();
        var uvAt = end - 64;
        for (var i = 0; i < 4; i++)
        {
            U16(result, uvAt + (i * 4), BitConverter.HalfToUInt16Bits((Half)points[i][0]));
            U16(result, uvAt + (i * 4) + 2, BitConverter.HalfToUInt16Bits((Half)points[i][1]));
        }

        var weightsAt = end - 48;
        Weights(result, weightsAt, 0, 1f, 0f);
        Weights(result, weightsAt, 1, 1f, 0f);
        Weights(result, weightsAt, 2, 1f, 0f);
        Weights(result, weightsAt, 3, 0.75f, 0.25f);
        new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 }.CopyTo(result, end - 16);
        return result;
    }
}
