using System.Globalization;
using EliteLevel.AssetStudio.Core;
using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;
using EliteLevel.AssetStudio.Rendering;

namespace EliteLevel.AssetStudio.Cli;

/// <summary>egas render and egas export --format gltf.</summary>
internal static class RenderCommands
{
    public static int Render(StudioSession session, IReadOnlyList<AssetEntry> rows, string outDir, string[] args, TextWriter stdout, TextWriter stderr)
    {
        var width = 1280;
        var height = 720;
        string? clipFilter = null;
        var frame = -1;
        float? yaw = null;
        float? pitch = null;
        var limit = 50;
        var options = new RasterOptions();
        for (var i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--size" when i + 1 < args.Length:
                    var parts = args[++i].Split('x', 'X');
                    if (parts.Length != 2 || !int.TryParse(parts[0], out width) || !int.TryParse(parts[1], out height) || width is < 16 or > 8192 || height is < 16 or > 8192)
                    {
                        stderr.WriteLine("--size is WIDTHxHEIGHT, 16 to 8192.");
                        return ExitCodes.Usage;
                    }

                    break;
                case "--clip" when i + 1 < args.Length:
                    clipFilter = args[++i];
                    break;
                case "--frame" when i + 1 < args.Length:
                    frame = int.Parse(args[++i], CultureInfo.InvariantCulture);
                    break;
                case "--yaw" when i + 1 < args.Length:
                    yaw = float.Parse(args[++i], CultureInfo.InvariantCulture) * MathF.PI / 180f;
                    break;
                case "--pitch" when i + 1 < args.Length:
                    pitch = float.Parse(args[++i], CultureInfo.InvariantCulture) * MathF.PI / 180f;
                    break;
                case "--limit" when i + 1 < args.Length:
                    limit = int.Parse(args[++i], CultureInfo.InvariantCulture);
                    break;
                case "--skeleton":
                    options = options with { Skeleton = true };
                    break;
                case "--wireframe":
                    options = options with { Wireframe = true };
                    break;
                case "--collision":
                    options = options with { Collision = true };
                    break;
                case "--no-textures":
                    options = options with { Textured = false };
                    break;
            }
        }

        Directory.CreateDirectory(outDir);
        var written = 0;
        foreach (var entry in rows.Where(row => row.Kind is AssetKind.Model or AssetKind.Texture or AssetKind.Animation).Take(limit))
        {
            var file = Path.Combine(outDir, SafeName(entry) + ".png");
            if (entry.Kind == AssetKind.Texture)
            {
                if (session.Source is ITextureReader textures && textures.CanReadTexture(entry))
                {
                    var texture = textures.ReadTextureAsync(entry, CancellationToken.None).AsTask().GetAwaiter().GetResult();
                    if (texture is { Decoded: true, Rgba: not null })
                    {
                        File.WriteAllBytes(file, PngWriter.Encode(texture.Rgba, texture.Width, texture.Height));
                        written++;
                    }
                }

                continue;
            }

            LoadedModel? loaded;
            AnimationClip? clip = null;
            if (entry.Kind == AssetKind.Animation)
            {
                if (session.Source is not IAnimationReader animations || !animations.CanReadAnimation(entry))
                {
                    continue;
                }

                clip = animations.ReadAnimationsAsync(entry, CancellationToken.None).AsTask().GetAwaiter().GetResult().FirstOrDefault();
                loaded = clip is null ? null : SceneLoader.FindModelForClipAsync(session, entry, clip, CancellationToken.None).GetAwaiter().GetResult();
            }
            else
            {
                loaded = SceneLoader.LoadModelAsync(session, entry, CancellationToken.None).GetAwaiter().GetResult();
                if (loaded is not null && clipFilter is not null && loaded.BoneCount > 0)
                {
                    clip = SceneLoader.FindClipsAsync(session, entry, loaded.BoneCount, CancellationToken.None).GetAwaiter().GetResult()
                        .FirstOrDefault(item => item.Clip.Name.Contains(clipFilter, StringComparison.OrdinalIgnoreCase))?.Clip;
                }
            }

            if (loaded is null || loaded.Model.Vertices.Length == 0)
            {
                continue;
            }

            IReadOnlyList<BonePose>? pose = null;
            if (clip is not null)
            {
                var clock = new AnimationClock();
                clock.SetClip(clip);
                clock.Scrub(frame >= 0 && clip.FrameCount > 1 ? Math.Clamp(frame / (float)(clip.FrameCount - 1), 0f, 1f) : 0.35f);
                pose = clock.Sample();
            }

            var posed = Posing.Pose(loaded.Model, pose);
            var camera = new OrbitCamera();
            var (min, max) = SoftwareRenderer.Bounds(loaded.Model, posed);
            camera.Frame(min, max);
            camera.Yaw = yaw ?? camera.Yaw;
            camera.Pitch = pitch ?? camera.Pitch;
            var pixels = SoftwareRenderer.Render(loaded.Model, posed, loaded.Texture, camera, width, height, options);
            File.WriteAllBytes(file, PngWriter.Encode(pixels, width, height));
            stdout.WriteLine($"{file}  {loaded.Model.Vertices.Length} verts{(clip is null ? "" : "  clip " + clip.Name)}");
            written++;
        }

        stdout.WriteLine($"Rendered {written}.");
        return ExitCodes.Ok;
    }

    public static int ExportGltf(StudioSession session, IReadOnlyList<AssetEntry> rows, string outDir, string clips, bool skipExisting, TextWriter stdout)
    {
        Directory.CreateDirectory(outDir);
        var written = 0;
        var skipped = 0;
        foreach (var entry in rows.Where(row => row.Kind == AssetKind.Model))
        {
            var file = Path.Combine(outDir, SafeName(entry) + ".glb");
            if (skipExisting && File.Exists(file))
            {
                skipped++;
                continue;
            }

            var loaded = SceneLoader.LoadModelAsync(session, entry, CancellationToken.None).GetAwaiter().GetResult();
            if (loaded is null || loaded.Model.Vertices.Length == 0)
            {
                skipped++;
                continue;
            }

            IReadOnlyList<AnimationClip> attached = [];
            if (loaded.BoneCount > 0 && clips != "none")
            {
                attached = SceneLoader.FindClipsAsync(session, entry, loaded.BoneCount, CancellationToken.None).GetAwaiter().GetResult()
                    .Where(item => clips == "matching" || item.SameContainer)
                    .Select(item => item.Clip)
                    .ToList();
            }

            var glb = GltfExporter.ExportGlb(loaded.Model, loaded.Texture, attached, new GltfExportOptions { MirrorX = loaded.MirrorXForGltf });
            File.WriteAllBytes(file, glb);
            written++;
        }

        stdout.WriteLine($"Wrote {written} glTF models, skipped {skipped}.");
        return ExitCodes.Ok;
    }

    private static string SafeName(AssetEntry entry)
    {
        var container = Path.GetFileNameWithoutExtension(entry.ContainerPath ?? "");
        var name = (container.Length > 0 ? container + "__" : "") + entry.Name;
        foreach (var bad in Path.GetInvalidFileNameChars().Append('/').Append('\\'))
        {
            name = name.Replace(bad, '_');
        }

        return name.Length > 120 ? name[..120] : name;
    }
}
