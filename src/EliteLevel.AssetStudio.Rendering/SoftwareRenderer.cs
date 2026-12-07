using System.Numerics;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Rendering;

public sealed record RasterOptions
{
    public bool Textured { get; init; } = true;
    public bool Wireframe { get; init; }
    public bool Skeleton { get; init; }
    public bool Collision { get; init; }

    /// <summary>Top and bottom of the background gradient, 0xRRGGBB.</summary>
    public uint BackgroundTop { get; init; } = 0x2A2527;
    public uint BackgroundBottom { get; init; } = 0x141113;
    public uint Accent { get; init; } = 0xB48C28;
}

/// <summary>
/// A small CPU rasteriser: perspective-correct UVs, bilinear texels, alpha test, Gouraud
/// headlight shading, near-plane clipping and a float depth buffer. Needs no GPU, so the
/// preview, thumbnails and the CLI render the same pixels on every platform.
/// </summary>
public sealed class SoftwareRenderer
{
    private const float NearW = 1e-5f;

    public static byte[] Render(
        ModelAsset model,
        PosedModel posed,
        Func<int, TextureAsset?> textures,
        OrbitCamera camera,
        int width,
        int height,
        RasterOptions? options = null)
    {
        options ??= new RasterOptions();
        var target = new Target(width, height);
        target.Clear(options.BackgroundTop, options.BackgroundBottom);
        var viewProjection = camera.View * camera.Projection(width / (float)height);
        var light = Vector3.Normalize(camera.Eye - camera.Target + new Vector3(0, camera.Distance * 0.6f, 0));
        var clip = new Vector4[posed.Positions.Length];
        var shade = new float[posed.Positions.Length];
        for (var i = 0; i < clip.Length; i++)
        {
            clip[i] = Vector4.Transform(new Vector4(posed.Positions[i], 1f), viewProjection);
            var normal = posed.Normals[i];
            var length = normal.Length();
            shade[i] = length > 1e-6f ? 0.55f + 0.5f * MathF.Abs(Vector3.Dot(normal / length, light)) : -1f;
        }

        var cache = new Dictionary<int, TextureAsset?>();
        foreach (var surface in model.Surfaces)
        {
            if (surface.Collision && !options.Collision)
            {
                continue;
            }

            var material = surface.MaterialIndex >= 0 && surface.MaterialIndex < model.Materials.Length ? model.Materials[surface.MaterialIndex] : null;
            TextureAsset? texture = null;
            if (options.Textured && material?.TextureIndex is int textureIndex)
            {
                if (!cache.TryGetValue(textureIndex, out texture))
                {
                    texture = textures(textureIndex);
                    if (texture is not { Decoded: true, Rgba: not null } || texture.Width <= 0 || texture.Height <= 0)
                    {
                        texture = null;
                    }

                    cache[textureIndex] = texture;
                }
            }

            var indices = surface.Indices;
            for (var t = 0; t + 2 < indices.Length; t += 3)
            {
                int a = indices[t], b = indices[t + 1], c = indices[t + 2];
                if ((uint)a >= clip.Length || (uint)b >= clip.Length || (uint)c >= clip.Length || a == b || b == c || a == c)
                {
                    continue;
                }

                var faceShade = 1f;
                if (shade[a] < 0f || shade[b] < 0f || shade[c] < 0f)
                {
                    var n = Vector3.Cross(posed.Positions[b] - posed.Positions[a], posed.Positions[c] - posed.Positions[a]);
                    var length = n.Length();
                    faceShade = length > 1e-12f ? 0.55f + 0.5f * MathF.Abs(Vector3.Dot(n / length, light)) : 0.6f;
                }

                var va = Make(model.Vertices[a], clip[a], shade[a] < 0f ? faceShade : shade[a], surface.Collision);
                var vb = Make(model.Vertices[b], clip[b], shade[b] < 0f ? faceShade : shade[b], surface.Collision);
                var vc = Make(model.Vertices[c], clip[c], shade[c] < 0f ? faceShade : shade[c], surface.Collision);
                DrawClipped(target, va, vb, vc, texture, options.Wireframe);
            }
        }

        if (options.Skeleton && posed.BonePositions.Length > 0)
        {
            DrawSkeleton(target, posed, viewProjection, options.Accent);
        }

        return target.Pixels;
    }

    /// <summary>Axis-aligned bounds of the drawn (non-collision) geometry, or of every vertex when nothing is drawn.</summary>
    public static (Vector3 Min, Vector3 Max) Bounds(ModelAsset model, PosedModel posed)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var surface in model.Surfaces.Where(surface => !surface.Collision))
        {
            foreach (var index in surface.Indices)
            {
                if ((uint)index < posed.Positions.Length)
                {
                    min = Vector3.Min(min, posed.Positions[index]);
                    max = Vector3.Max(max, posed.Positions[index]);
                }
            }
        }

        if (min.X > max.X)
        {
            foreach (var point in posed.Positions.Concat(posed.BonePositions))
            {
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
        }

        return min.X > max.X ? (new Vector3(-1), new Vector3(1)) : (min, max);
    }

    private readonly struct Vert(Vector4 clip, Vector2 uv, Vector4 color)
    {
        public readonly Vector4 Clip = clip;
        public readonly Vector2 Uv = uv;
        public readonly Vector4 Color = color;

        public static Vert Lerp(Vert a, Vert b, float t) =>
            new(Vector4.Lerp(a.Clip, b.Clip, t), Vector2.Lerp(a.Uv, b.Uv, t), Vector4.Lerp(a.Color, b.Color, t));
    }

    private static Vert Make(MeshVertex vertex, Vector4 clip, float shade, bool collision)
    {
        var color = collision
            ? new Vector4(0.9f, 0.3f, 0.3f, 1f)
            : new Vector4(vertex.Color.X, vertex.Color.Y, vertex.Color.Z, vertex.Color.W);
        return new Vert(clip, new Vector2(vertex.Uv.X, vertex.Uv.Y), new Vector4(color.X * shade, color.Y * shade, color.Z * shade, color.W));
    }

    private static void DrawClipped(Target target, Vert a, Vert b, Vert c, TextureAsset? texture, bool wire)
    {
        Span<Vert> input = [a, b, c];
        if (a.Clip.W > NearW && b.Clip.W > NearW && c.Clip.W > NearW)
        {
            Raster(target, a, b, c, texture, wire);
            return;
        }

        // Clip against w = NearW (Sutherland-Hodgman, one plane).
        Span<Vert> output = stackalloc Vert[4];
        var count = 0;
        for (var i = 0; i < 3; i++)
        {
            var current = input[i];
            var next = input[(i + 1) % 3];
            var currentIn = current.Clip.W > NearW;
            var nextIn = next.Clip.W > NearW;
            if (currentIn)
            {
                output[count++] = current;
            }

            if (currentIn != nextIn)
            {
                var t = (NearW - current.Clip.W) / (next.Clip.W - current.Clip.W);
                output[count++] = Vert.Lerp(current, next, t);
            }
        }

        for (var i = 1; i + 1 < count; i++)
        {
            Raster(target, output[0], output[i], output[i + 1], texture, wire);
        }
    }

    private static void Raster(Target target, Vert a, Vert b, Vert c, TextureAsset? texture, bool wire)
    {
        var w = target.Width;
        var h = target.Height;
        var ia = 1f / a.Clip.W;
        var ib = 1f / b.Clip.W;
        var ic = 1f / c.Clip.W;
        var ax = (a.Clip.X * ia * 0.5f + 0.5f) * w;
        var ay = (0.5f - a.Clip.Y * ia * 0.5f) * h;
        var bx = (b.Clip.X * ib * 0.5f + 0.5f) * w;
        var by = (0.5f - b.Clip.Y * ib * 0.5f) * h;
        var cx = (c.Clip.X * ic * 0.5f + 0.5f) * w;
        var cy = (0.5f - c.Clip.Y * ic * 0.5f) * h;
        var az = a.Clip.Z * ia;
        var bz = b.Clip.Z * ib;
        var cz = c.Clip.Z * ic;
        var area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
        if (MathF.Abs(area) < 1e-9f || float.IsNaN(area))
        {
            return;
        }

        var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(ax, MathF.Min(bx, cx))));
        var maxX = Math.Min(w - 1, (int)MathF.Ceiling(MathF.Max(ax, MathF.Max(bx, cx))));
        var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(ay, MathF.Min(by, cy))));
        var maxY = Math.Min(h - 1, (int)MathF.Ceiling(MathF.Max(ay, MathF.Max(by, cy))));
        if (minX > maxX || minY > maxY)
        {
            return;
        }

        var inverseArea = 1f / area;
        var uvA = a.Uv * ia;
        var uvB = b.Uv * ib;
        var uvC = c.Uv * ic;
        var colA = a.Color * ia;
        var colB = b.Color * ib;
        var colC = c.Color * ic;
        var pixels = target.Pixels;
        var depth = target.Depth;
        for (var y = minY; y <= maxY; y++)
        {
            var py = y + 0.5f;
            for (var x = minX; x <= maxX; x++)
            {
                var px = x + 0.5f;
                var w0 = ((bx - px) * (cy - py) - (by - py) * (cx - px)) * inverseArea;
                var w1 = ((cx - px) * (ay - py) - (cy - py) * (ax - px)) * inverseArea;
                var w2 = 1f - w0 - w1;
                if (w0 < 0f || w1 < 0f || w2 < 0f)
                {
                    continue;
                }

                var z = w0 * az + w1 * bz + w2 * cz;
                var at = y * w + x;
                if (z < 0f || z >= depth[at])
                {
                    continue;
                }

                var oneOverW = w0 * ia + w1 * ib + w2 * ic;
                var correction = 1f / oneOverW;
                var color = (colA * w0 + colB * w1 + colC * w2) * correction;
                if (texture is not null)
                {
                    var uv = (uvA * w0 + uvB * w1 + uvC * w2) * correction;
                    var texel = Sample(texture, uv);
                    if (texel.W < 0.5f)
                    {
                        continue;
                    }

                    color = new Vector4(color.X * texel.X, color.Y * texel.Y, color.Z * texel.Z, 1f);
                }

                if (wire && MathF.Min(w0, MathF.Min(w1, w2)) * MathF.Abs(area) / MaxEdge(ax, ay, bx, by, cx, cy) < 0.9f)
                {
                    color = new Vector4(0.95f, 0.78f, 0.35f, 1f);
                }

                depth[at] = z;
                var o = at * 4;
                pixels[o] = ToByte(color.X);
                pixels[o + 1] = ToByte(color.Y);
                pixels[o + 2] = ToByte(color.Z);
                pixels[o + 3] = 255;
            }
        }
    }

    private static float MaxEdge(float ax, float ay, float bx, float by, float cx, float cy)
    {
        var ab = MathF.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
        var bc = MathF.Sqrt((cx - bx) * (cx - bx) + (cy - by) * (cy - by));
        var ca = MathF.Sqrt((ax - cx) * (ax - cx) + (ay - cy) * (ay - cy));
        return MathF.Max(1e-3f, MathF.Max(ab, MathF.Max(bc, ca)));
    }

    private static Vector4 Sample(TextureAsset texture, Vector2 uv)
    {
        var rgba = texture.Rgba!;
        var tw = texture.Width;
        var th = texture.Height;
        var u = uv.X - MathF.Floor(uv.X);
        var v = uv.Y - MathF.Floor(uv.Y);
        var fx = u * tw - 0.5f;
        var fy = v * th - 0.5f;
        var x0 = (int)MathF.Floor(fx);
        var y0 = (int)MathF.Floor(fy);
        var tx = fx - x0;
        var ty = fy - y0;
        var c00 = Texel(rgba, tw, th, x0, y0);
        var c10 = Texel(rgba, tw, th, x0 + 1, y0);
        var c01 = Texel(rgba, tw, th, x0, y0 + 1);
        var c11 = Texel(rgba, tw, th, x0 + 1, y0 + 1);
        return Vector4.Lerp(Vector4.Lerp(c00, c10, tx), Vector4.Lerp(c01, c11, tx), ty);
    }

    private static Vector4 Texel(byte[] rgba, int width, int height, int x, int y)
    {
        x = ((x % width) + width) % width;
        y = ((y % height) + height) % height;
        var o = (y * width + x) * 4;
        if (o + 3 >= rgba.Length)
        {
            return Vector4.One;
        }

        const float scale = 1f / 255f;
        return new Vector4(rgba[o] * scale, rgba[o + 1] * scale, rgba[o + 2] * scale, rgba[o + 3] * scale);
    }

    private static void DrawSkeleton(Target target, PosedModel posed, Matrix4x4 viewProjection, uint accent)
    {
        var screen = new Vector3[posed.BonePositions.Length];
        for (var i = 0; i < screen.Length; i++)
        {
            var clip = Vector4.Transform(new Vector4(posed.BonePositions[i], 1f), viewProjection);
            var hidden = i < posed.HiddenBones.Length && posed.HiddenBones[i];
            screen[i] = !hidden && clip.W > NearW
                ? new Vector3((clip.X / clip.W * 0.5f + 0.5f) * target.Width, (0.5f - clip.Y / clip.W * 0.5f) * target.Height, 1f)
                : new Vector3(0, 0, -1f);
        }

        for (var i = 0; i < screen.Length; i++)
        {
            var parent = i < posed.BoneParents.Length ? posed.BoneParents[i] : -1;
            if (parent >= 0 && parent < screen.Length && screen[i].Z > 0 && screen[parent].Z > 0)
            {
                target.Line(screen[parent].X, screen[parent].Y, screen[i].X, screen[i].Y, accent);
            }

            if (screen[i].Z > 0)
            {
                target.Dot(screen[i].X, screen[i].Y, 0xF2E6C8);
            }
        }
    }

    private static byte ToByte(float value) => (byte)Math.Clamp((int)(value * 255f + 0.5f), 0, 255);

    private sealed class Target
    {
        public Target(int width, int height)
        {
            Width = Math.Max(1, width);
            Height = Math.Max(1, height);
            Pixels = new byte[Width * Height * 4];
            Depth = new float[Width * Height];
        }

        public int Width { get; }
        public int Height { get; }
        public byte[] Pixels { get; }
        public float[] Depth { get; }

        public void Clear(uint top, uint bottom)
        {
            Array.Fill(Depth, float.MaxValue);
            for (var y = 0; y < Height; y++)
            {
                var t = Height <= 1 ? 0f : y / (float)(Height - 1);
                var r = (byte)Lerp((top >> 16) & 0xFF, (bottom >> 16) & 0xFF, t);
                var g = (byte)Lerp((top >> 8) & 0xFF, (bottom >> 8) & 0xFF, t);
                var b = (byte)Lerp(top & 0xFF, bottom & 0xFF, t);
                for (var x = 0; x < Width; x++)
                {
                    var o = (y * Width + x) * 4;
                    Pixels[o] = r;
                    Pixels[o + 1] = g;
                    Pixels[o + 2] = b;
                    Pixels[o + 3] = 255;
                }
            }
        }

        public void Line(float x0, float y0, float x1, float y1, uint rgb)
        {
            var steps = (int)MathF.Ceiling(MathF.Max(MathF.Abs(x1 - x0), MathF.Abs(y1 - y0)));
            for (var i = 0; i <= steps; i++)
            {
                var t = steps == 0 ? 0f : i / (float)steps;
                Plot((int)(x0 + (x1 - x0) * t), (int)(y0 + (y1 - y0) * t), rgb);
                Plot((int)(x0 + (x1 - x0) * t) + 1, (int)(y0 + (y1 - y0) * t), rgb);
            }
        }

        public void Dot(float x, float y, uint rgb)
        {
            for (var dy = -2; dy <= 2; dy++)
            {
                for (var dx = -2; dx <= 2; dx++)
                {
                    if (dx * dx + dy * dy <= 4)
                    {
                        Plot((int)x + dx, (int)y + dy, rgb);
                    }
                }
            }
        }

        private void Plot(int x, int y, uint rgb)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height)
            {
                return;
            }

            var o = (y * Width + x) * 4;
            Pixels[o] = (byte)(rgb >> 16);
            Pixels[o + 1] = (byte)(rgb >> 8);
            Pixels[o + 2] = (byte)rgb;
            Pixels[o + 3] = 255;
        }

        private static float Lerp(uint a, uint b, float t) => a + (b - (float)a) * t;
    }
}
