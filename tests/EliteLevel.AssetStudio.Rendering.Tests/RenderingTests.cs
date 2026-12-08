using System.Numerics;
using System.Text.Json;
using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Rendering.Tests;

public class RenderingTests
{
    private static ModelAsset Quad(bool skinned = false)
    {
        var n = new Vec3(0, 0, 1);
        var white = new Vec4(1, 1, 1, 1);
        MeshVertex[] vertices =
        [
            new(new Vec3(-1, 0, 0), n, new Vec2(0, 1), white),
            new(new Vec3(1, 0, 0), n, new Vec2(1, 1), white),
            new(new Vec3(1, 2, 0), n, new Vec2(1, 0), white),
            new(new Vec3(-1, 2, 0), n, new Vec2(0, 0), white)
        ];
        var surface = new MeshSurface("quad", [0, 1, 2, 0, 2, 3], 0, false);
        var material = new MaterialSlot("red", 0, BlendMode.Opaque, 1f, null);
        Skeleton? skeleton = null;
        VertexSkin[]? skin = null;
        if (skinned)
        {
            skeleton = new Skeleton([new Bone(0, -1, "root", Vec3.Zero, Vec3.Zero), new Bone(1, 0, "top", new Vec3(0, 1, 0), new Vec3(0, 1, 0))]);
            skin = [new(0, 0, 0, 0, 1, 0, 0, 0), new(0, 0, 0, 0, 1, 0, 0, 0), new(1, 0, 0, 0, 1, 0, 0, 0), new(1, 0, 0, 0, 1, 0, 0, 0)];
        }

        return new ModelAsset("quad", vertices, [surface], [material], skeleton, skin, null);
    }

    private static TextureAsset Red => new("red", 2, 2, 1, Enumerable.Repeat(new byte[] { 255, 0, 0, 255 }, 4).SelectMany(x => x).ToArray(), true, "RGBA8", null, null);

    [Fact]
    public void Textured_quad_fills_the_centre_with_the_texture()
    {
        var model = Quad();
        var posed = Posing.Pose(model, null);
        var camera = new OrbitCamera { Yaw = 0, Pitch = 0 };
        var (min, max) = SoftwareRenderer.Bounds(model, posed);
        camera.Frame(min, max);
        var pixels = SoftwareRenderer.Render(model, posed, _ => Red, camera, 64, 64);
        var centre = (32 * 64 + 32) * 4;
        Assert.True(pixels[centre] > 150, "red channel");
        Assert.True(pixels[centre + 1] < 40 && pixels[centre + 2] < 40, "green and blue stay low");
        Assert.True(pixels[0] < 80, "corner keeps the background");
    }

    [Fact]
    public void Camera_inside_the_mesh_is_clipped_not_crashed()
    {
        var model = Quad();
        var posed = Posing.Pose(model, null);
        var camera = new OrbitCamera { Target = new Vector3(0, 1, 0), Distance = 0.001f, Yaw = 0.3f, Pitch = 0.1f };
        var pixels = SoftwareRenderer.Render(model, posed, _ => Red, camera, 32, 32, new RasterOptions { Wireframe = true, Skeleton = true });
        Assert.Equal(32 * 32 * 4, pixels.Length);
    }

    [Fact]
    public void Rotating_a_bone_moves_its_vertices_about_the_bind_position()
    {
        var model = Quad(skinned: true);
        var half = MathF.Sqrt(0.5f);
        var pose = new List<BonePose> { new(1, "top", Vec3.Zero, new Quat(0, 0, half, half), HasTranslation: false) };
        var posed = Posing.Pose(model, pose);
        // Vertex 2 sits at (1,2,0); bone 1 at (0,1,0). A 90 degree turn about Z puts it at (-1,2,0).
        Assert.Equal(-1f, posed.Positions[2].X, 3);
        Assert.Equal(2f, posed.Positions[2].Y, 3);
        Assert.Equal(new Vector3(-1, 0, 0), posed.Positions[0]);
        Assert.Equal(new Vector3(0, 1, 0), posed.BonePositions[1]);
    }

    [Fact]
    public void Glb_has_a_valid_header_skin_texture_and_clip()
    {
        var model = Quad(skinned: true);
        var clip = new AnimationClip("wave", 2, 30f, true, true,
            [new AnimationTrack(1, "top", [new AnimationSample(null, Quat.Identity), new AnimationSample(null, new Quat(0, 0, 0.7071f, 0.7071f))])], 0);
        var glb = GltfExporter.ExportGlb(model, _ => Red, [clip], new GltfExportOptions { MirrorX = true });
        Assert.Equal(0x46546C67u, BitConverter.ToUInt32(glb, 0));
        Assert.Equal((uint)glb.Length, BitConverter.ToUInt32(glb, 8));
        var jsonLength = BitConverter.ToInt32(glb, 12);
        using var json = JsonDocument.Parse(glb.AsMemory(20, jsonLength));
        var root = json.RootElement;
        Assert.Equal(2, root.GetProperty("skins")[0].GetProperty("joints").GetArrayLength());
        Assert.Equal(1, root.GetProperty("images").GetArrayLength());
        Assert.Equal("wave", root.GetProperty("animations")[0].GetProperty("name").GetString());
        var min = root.GetProperty("accessors")[0].GetProperty("min");
        Assert.Equal(-1f, min[0].GetSingle());
        Assert.Equal(0x004E4942u, BitConverter.ToUInt32(glb, 20 + jsonLength + 4));
    }

    [Fact]
    public void Glb_animation_outputs_carry_no_vertex_buffer_target()
    {
        var model = Quad(skinned: true);
        var clip = new AnimationClip("step", 2, 30f, false, true,
            [new AnimationTrack(0, "root", [new AnimationSample(new Vec3(0, 0, 0), Quat.Identity), new AnimationSample(new Vec3(0, 0, 1), Quat.Identity)])], 0);
        var glb = GltfExporter.ExportGlb(model, _ => Red, [clip]);
        var jsonLength = BitConverter.ToInt32(glb, 12);
        using var json = JsonDocument.Parse(glb.AsMemory(20, jsonLength));
        var root = json.RootElement;
        var accessors = root.GetProperty("accessors");
        var views = root.GetProperty("bufferViews");
        var outputs = root.GetProperty("animations")[0].GetProperty("samplers").EnumerateArray().Select(sampler => sampler.GetProperty("output").GetInt32()).ToList();
        Assert.Equal(2, outputs.Count);
        foreach (var output in outputs)
        {
            var view = views[accessors[output].GetProperty("bufferView").GetInt32()];
            Assert.False(view.TryGetProperty("target", out _));
        }
    }

    [Fact]
    public void Png_starts_with_the_signature_and_ends_with_iend()
    {
        var png = PngWriter.Encode(Red.Rgba!, 2, 2);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        Assert.Equal("IEND", System.Text.Encoding.ASCII.GetString(png, png.Length - 8, 4));
    }
}
