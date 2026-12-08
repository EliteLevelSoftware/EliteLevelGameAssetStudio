using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>
/// The game is Z-up; the viewer and glTF are Y-up. (x, y, z) becomes (x, z, −y), a −90° turn
/// about X, so nothing is mirrored and winding is kept. Readers stay in game space and the
/// source turns their output on the way out.
/// </summary>
internal static class Axes
{
    public static Vec3 ToYUp(Vec3 v) => new(v.X, v.Z, -v.Y);

    public static Quat ToYUp(Quat q) => new(q.X, q.Z, -q.Y, q.W);

    public static ModelAsset ToYUp(ModelAsset model) => model with
    {
        Vertices = model.Vertices.Select(v => v with { Position = ToYUp(v.Position), Normal = ToYUp(v.Normal) }).ToArray(),
        Skeleton = model.Skeleton is null
            ? null
            : new Skeleton(model.Skeleton.Bones.Select(b => b with { BindWorld = ToYUp(b.BindWorld), BindLocal = ToYUp(b.BindLocal) }).ToArray())
    };

    public static AnimationClip ToYUp(AnimationClip clip) => clip with
    {
        Tracks = clip.Tracks.Select(track => track with
        {
            Samples = track.Samples.Select(s => new AnimationSample(s.Translation is { } t ? ToYUp(t) : null, ToYUp(s.Rotation))).ToArray()
        }).ToArray()
    };
}
