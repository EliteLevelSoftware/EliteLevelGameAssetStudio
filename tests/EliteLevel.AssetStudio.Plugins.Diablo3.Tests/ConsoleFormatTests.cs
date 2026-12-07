using System.Buffers.Binary;
using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Diablo3.Tests;

public class ConsoleFormatTests
{
    private static readonly ushort[] BlockColors = [0xF800, 0x07E0, 0x001F, 0xFFFF];

    [Theory]
    [InlineData(32, 32, 8)]
    [InlineData(64, 16, 16)]
    [InlineData(16, 8, 4)]
    public void Xbox360_tiling_maps_every_block_to_its_own_slot(int wide, int high, int bytes)
    {
        var seen = new HashSet<int>();
        for (var y = 0; y < high; y++)
        {
            for (var x = 0; x < wide; x++)
            {
                Assert.True(seen.Add(TextureSwizzle.Xbox360(x, y, wide, bytes)));
            }
        }
    }

    [Theory]
    [InlineData(16, 16, 8)]
    [InlineData(512, 64, 16)]
    public void Tegra_block_linear_maps_every_block_to_its_own_slot(int wide, int high, int bytes)
    {
        var blockHeight = TextureSwizzle.TegraBlockHeight(high);
        var seen = new HashSet<int>();
        for (var y = 0; y < high; y++)
        {
            for (var x = 0; x < wide; x++)
            {
                var offset = TextureSwizzle.Tegra(x, y, wide, bytes, blockHeight);
                Assert.Equal(0, offset % bytes);
                Assert.True(seen.Add(offset));
            }
        }
    }

    [Fact]
    public void Tegra_block_height_follows_the_image_height()
    {
        Assert.Equal(2, TextureSwizzle.TegraBlockHeight(16));
        Assert.Equal(8, TextureSwizzle.TegraBlockHeight(64));
        Assert.Equal(16, TextureSwizzle.TegraBlockHeight(512));
    }

    [Theory]
    [InlineData(ConsolePlatform.Xbox360, true)]
    [InlineData(ConsolePlatform.PS3, true)]
    [InlineData(ConsolePlatform.Switch, false)]
    public void Dxt1_texture_untiles_on_each_console(ConsolePlatform platform, bool big)
    {
        var bytes = SyntheticTexture(platform, big);
        var texture = D3Texture.Read(bytes, platform, "test.tex");
        Assert.True(texture.Decoded, texture.Note);
        Assert.Equal(8, texture.Width);
        Assert.StartsWith("DXT1", texture.Format);
        Assert.Equal([255, 0, 0, 255], Pixel(texture, 0, 0));
        Assert.Equal([0, 255, 0, 255], Pixel(texture, 4, 0));
        Assert.Equal([0, 0, 255, 255], Pixel(texture, 0, 4));
        Assert.Equal([255, 255, 255, 255], Pixel(texture, 7, 7));
    }

    [Fact]
    public void Unknown_pixel_format_reports_instead_of_failing()
    {
        var sno = new SnoBuilder(true, 0x200);
        sno.I32(0x10, 99);
        sno.I32(0x14, 4);
        sno.I32(0x18, 4);
        sno.Pointer(0x30, 0x100, 16);
        var texture = D3Texture.Read(sno.Build(1, 0x3D), ConsolePlatform.Xbox360, "odd.tex");
        Assert.False(texture.Decoded);
        Assert.Contains("99", texture.Note);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void Appearance_reads_bones_pieces_and_the_diffuse_texture(bool big, bool ps3, bool isStatic)
    {
        var layout = ps3 ? AppearanceLayout.PS3 : AppearanceLayout.Unified;
        var model = D3Appearance.Read(SyntheticAppearance(layout, big, isStatic), "zombie.app");

        Assert.Same(layout, model.Layout);
        Assert.Equal([50133], model.TextureSnos);
        var mesh = model.Model;
        Assert.Equal(3, mesh.Vertices.Length);
        Assert.Equal([0, 1, 2], mesh.Surfaces.Single().Indices);
        Assert.Equal(0, mesh.Materials[mesh.Surfaces[0].MaterialIndex].TextureIndex);

        // File (0, 2, 6) Z-up becomes (0, 6, -2) Y-up.
        var first = mesh.Vertices[0];
        Assert.Equal(0f, first.Position.X, 3);
        Assert.Equal(6f, first.Position.Y, 3);
        Assert.Equal(-2f, first.Position.Z, 3);
        Assert.Equal(1f, first.Normal.X, 2);
        Assert.Equal(0.5f, first.Uv.X, 3);
        Assert.Equal(1f, first.Uv.Y, 3);

        var bones = mesh.Skeleton!.Bones;
        Assert.Equal(-1, bones[0].Parent);
        Assert.Equal(0, bones[1].Parent);
        Assert.Equal(new Vec3(1, 3, -2), bones[0].BindWorld);
        Assert.Equal(new Vec3(0, 2, 0), bones[1].BindLocal);
    }

    [Fact]
    public void Ps3_pieces_read_every_geometry_batch()
    {
        var layout = AppearanceLayout.PS3;
        var data = SyntheticAppearance(layout, true, false);
        var block = data.AsSpan(SnoFile.Base + 0xA00, 0xA0).ToArray();
        block.CopyTo(data, SnoFile.Base + 0x1000);
        block.CopyTo(data, SnoFile.Base + 0x10A0);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(SnoFile.Base + 0x800 + layout.SubObjectGeometry), 0x1000);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(SnoFile.Base + 0x800 + layout.SubObjectGeometry + 4), 0x140);

        var mesh = D3Appearance.Read(data, "batched.app").Model;

        Assert.Equal(6, mesh.Vertices.Length);
        Assert.Equal([0, 1, 2, 3, 4, 5], mesh.Surfaces.Single().Indices);
    }

    [Fact]
    public void Appearance_with_an_unknown_layout_says_so()
    {
        var sno = new SnoBuilder(true, 0x400);
        sno.I32(0x60, 1);
        sno.Pointer(0x64, 0x100, 123);
        var error = Assert.Throws<InvalidDataException>(() => D3Appearance.Read(sno.Build(1, 0x12E), "odd.app"));
        Assert.Contains("layout", error.Message);
    }

    [Fact]
    public void Cpk_versions_name_their_console()
    {
        Assert.Equal(ConsolePlatform.PS3, ConsolePlatforms.FromCpk(new CpkHeader { Version = 6, BigEndian = true }));
        Assert.Equal(ConsolePlatform.Xbox360, ConsolePlatforms.FromCpk(new CpkHeader { Version = 7, BigEndian = true }));
        Assert.Equal(ConsolePlatform.Switch, ConsolePlatforms.FromCpk(new CpkHeader { Version = 7, BigEndian = false }));
    }

    private static byte[] Pixel(TextureAsset texture, int x, int y) => texture.Rgba!.AsSpan(((y * texture.Width) + x) * 4, 4).ToArray();

    /// <summary>8 x 8 DXT1, four solid blocks (red, green, blue, white), laid out the way each console stores it.</summary>
    private static byte[] SyntheticTexture(ConsolePlatform platform, bool big)
    {
        const int dataOffset = 0x100;
        var data = new byte[platform == ConsolePlatform.Xbox360 ? 8192 : platform == ConsolePlatform.Switch ? 1024 : 32];
        var start = 0;
        if (platform == ConsolePlatform.Switch)
        {
            "NvFD"u8.CopyTo(data);
            start = D3Texture.SwitchHeaderSize;
        }

        for (var k = 0; k < 4; k++)
        {
            var (x, y) = (k % 2, k / 2);
            var block = new byte[8];
            BinaryPrimitives.WriteUInt16LittleEndian(block, BlockColors[k]);
            var at = platform switch
            {
                ConsolePlatform.Xbox360 => TextureSwizzle.Xbox360(x, y, 2, 8) * 8,
                ConsolePlatform.Switch => TextureSwizzle.Tegra(x, y, 2, 8, TextureSwizzle.TegraBlockHeight(2)),
                _ => ((y * 2) + x) * 8
            };
            if (platform == ConsolePlatform.Xbox360)
            {
                for (var i = 0; i < 8; i += 2)
                {
                    (block[i], block[i + 1]) = (block[i + 1], block[i]);
                }
            }

            block.CopyTo(data, start + at);
        }

        var sno = new SnoBuilder(big, dataOffset + data.Length);
        sno.I32(0x10, 10);
        sno.I32(0x14, 8);
        sno.I32(0x18, 8);
        sno.I32(0x20, 1);
        sno.Pointer(0x30, dataOffset, data.Length);
        sno.Bytes(dataOffset, data);
        return sno.Build(7, 0x3D);
    }

    /// <summary>
    /// Two bones, one material with diffuse SNO 50133, one piece with three quantised vertices. A static piece has no
    /// geometry block on the Xbox 360 / Switch (shared index buffer) and the normal beside the UV on the PS3.
    /// </summary>
    private static byte[] SyntheticAppearance(AppearanceLayout layout, bool big, bool isStatic)
    {
        var sno = new SnoBuilder(big, 0x2000);
        sno.I32(0x14, 2);
        sno.Pointer(0x18, 0x400, 2 * layout.BoneStride);
        for (var b = 0; b < 2; b++)
        {
            var at = 0x400 + (b * layout.BoneStride);
            sno.U32(at, 0xAAAA0000u + (uint)b);
            sno.I32(at + layout.BoneParent, b - 1);
            sno.F32(at + layout.BoneBindPosition, 1);
            sno.F32(at + layout.BoneBindPosition + 4, 2);
            sno.F32(at + layout.BoneBindPosition + 8, 3 + (2 * b));
        }

        sno.I32(layout.MaterialCount, 1);
        sno.Pointer(layout.Materials, 0x600, layout.MaterialStride);
        sno.U32(0x600, 0x12345678);
        sno.Pointer(0x608, 0x700, 0x60);
        sno.Pointer(0x700 + layout.StateTextures, 0x780, layout.TextureStride);
        sno.I32(0x780, 1);
        sno.I32(0x780 + layout.TextureSno, 50133);

        sno.I32(0x60, 1);
        sno.Pointer(0x64, 0x800, layout.SubObjectStride);
        sno.U32(0x800 + layout.SubObjectMaterial, 0x12345678);
        sno.F32(0x800 + layout.SubObjectOrigin, -1);
        sno.F32(0x800 + layout.SubObjectOrigin + 8, 6);
        for (var i = 0; i < 3; i++)
        {
            sno.F32(0x800 + layout.SubObjectScale + (i * 4), 1 / 512f);
        }

        const int g = 0xA00;
        int positions, normals, uvs, stride, uvStride;
        if (layout.SplitStreams && isStatic)
        {
            sno.Pointer(0x800 + layout.SubObjectGeometry, g, 0xA0);
            sno.I32(g + 0x10, 3);
            sno.Pointer(g + 0x18, 0xC00, 6);
            sno.I32(g + 0x24, 3);
            sno.Pointer(g + 0x2C, 0xB00, 18);
            sno.Pointer(g + 0x6C, 0xD00, 60);
            (positions, normals, uvs, stride, uvStride) = (0xB00, 0xD00, 0xD0C, 6, 20);
        }
        else if (isStatic)
        {
            sno.I32(0x800 + 0x28, 3);
            sno.I32(0x800 + 0xA0, 3);
            sno.Pointer(0x800 + 0xB0, 0xB00, 3 * 28);
            sno.Pointer(0x210, 0xC00, 6);
            (positions, normals, uvs, stride, uvStride) = (0xB00, 0xB08, 0xB14, 28, 28);
        }
        else if (layout.SplitStreams)
        {
            sno.Pointer(0x800 + layout.SubObjectGeometry, g, 0xA0);
            sno.I32(g + 0x10, 3);
            sno.Pointer(g + 0x18, 0xC00, 6);
            sno.I32(g + 0x24, 3);
            sno.Pointer(g + 0x2C, 0xB00, 30);
            sno.Pointer(g + 0x6C, 0xD00, 48);
            (positions, normals, uvs, stride, uvStride) = (0xB00, 0xB06, 0xD08, 10, 16);
        }
        else
        {
            sno.Pointer(0x800 + layout.SubObjectGeometry, g, 0x68);
            sno.I32(g + 0x18, 3);
            sno.Pointer(g + 0x28, 0xB00, 3 * 36);
            sno.I32(g + 0x30, 3);
            sno.Pointer(g + 0x40, 0xC00, 6);
            (positions, normals, uvs, stride, uvStride) = (0xB00, 0xB08, 0xB14, 36, 36);
        }

        for (var v = 0; v < 3; v++)
        {
            sno.I16(positions + (v * stride), 512);
            sno.I16(positions + (v * stride) + 2, (short)(1024 + v));
            sno.I16(positions + (v * stride) + 4, 0);
            sno.Bytes(normals + (v * (normals >= 0xD00 ? uvStride : stride)), [254, 127, 127]);
            sno.Bytes(uvs + (v * uvStride), [0x00, 0x81, 0x00, 0x82]);
            sno.I16(0xC00 + (v * 2), (short)v);
        }

        return sno.Build(0x2C933, 0x12E);
    }
}
