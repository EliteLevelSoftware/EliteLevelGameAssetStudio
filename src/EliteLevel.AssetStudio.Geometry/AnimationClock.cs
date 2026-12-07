using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Geometry;

/// <summary>One bone's local pose. HasTranslation is false when the clip leaves the bind offset in place.</summary>
public readonly record struct BonePose(int Bone, string Name, Vec3 Translation, Quat Rotation, bool HasTranslation = true);

/// <summary>Play, pause, and scrub a clip. In place drops bone 0 translation.</summary>
public sealed class AnimationClock
{
    public AnimationClip? Clip { get; private set; }

    public bool Playing { get; private set; }

    public bool Loop { get; set; } = true;

    public bool InPlace { get; set; } = true;

    public float Speed { get; set; } = 1f;

    public float Time { get; private set; }

    public float Duration =>
        Clip is null || Clip.FramesPerSecond <= 0f || Clip.FrameCount <= 0
            ? 0f
            : Clip.FrameCount / Clip.FramesPerSecond;

    public int Frame
    {
        get
        {
            if (Clip is null || Clip.FrameCount <= 0 || Duration <= 0f)
            {
                return 0;
            }

            var frame = (int)(Time / Duration * Clip.FrameCount);
            return Math.Clamp(frame, 0, Clip.FrameCount - 1);
        }
    }

    public void SetClip(AnimationClip? clip)
    {
        Clip = clip;
        Time = 0f;
        Playing = false;
    }

    public void Play()
    {
        if (Clip is null)
        {
            return;
        }

        if (Duration > 0f && Time >= Duration)
        {
            Time = 0f;
        }

        Playing = true;
    }

    public void Pause() => Playing = false;

    public void Scrub(float normalised)
    {
        var span = Duration;
        Time = span <= 0f ? 0f : Math.Clamp(normalised, 0f, 1f) * span;
    }

    public void Advance(float seconds)
    {
        if (!Playing || Clip is null)
        {
            return;
        }

        Time += seconds * Speed;
        var span = Duration;
        if (span <= 0f)
        {
            Time = 0f;
            return;
        }

        if (Time >= span)
        {
            if (Loop)
            {
                Time %= span;
            }
            else
            {
                Time = span;
                Playing = false;
            }
        }
        else if (Time < 0f)
        {
            Time = 0f;
        }
    }

    public IReadOnlyList<BonePose> Sample()
    {
        if (Clip is null)
        {
            return [];
        }

        var frame = Frame;
        var poses = new List<BonePose>(Clip.Tracks.Count);
        foreach (var track in Clip.Tracks)
        {
            if (track.Samples.Count == 0)
            {
                continue;
            }

            var sample = track.Samples[Math.Clamp(frame, 0, track.Samples.Count - 1)];
            var translation = sample.Translation ?? Vec3.Zero;
            var hasTranslation = sample.Translation is not null;
            if (InPlace && track.Bone == 0)
            {
                translation = Vec3.Zero;
                hasTranslation = false;
            }

            poses.Add(new BonePose(track.Bone, track.BoneName, translation, sample.Rotation, hasTranslation));
        }

        return poses;
    }

    public static Vec3[] WorldTranslations(IReadOnlyList<BonePose> local, IReadOnlyList<int> parents)
    {
        var count = local.Count;
        var worldT = new Vec3[count];
        var worldR = new Quat[count];
        for (var i = 0; i < count; i++)
        {
            var parent = i < parents.Count ? parents[i] : -1;
            if (parent >= 0 && parent < i)
            {
                worldR[i] = Multiply(worldR[parent], local[i].Rotation);
                var rotated = Quaternions.Rotate(worldR[parent], local[i].Translation);
                var origin = worldT[parent];
                worldT[i] = new Vec3(origin.X + rotated.X, origin.Y + rotated.Y, origin.Z + rotated.Z);
            }
            else
            {
                worldR[i] = local[i].Rotation;
                worldT[i] = local[i].Translation;
            }
        }

        return worldT;
    }

    private static Quat Multiply(Quat left, Quat right)
    {
        return new Quat(
            left.W * right.X + left.X * right.W + left.Y * right.Z - left.Z * right.Y,
            left.W * right.Y - left.X * right.Z + left.Y * right.W + left.Z * right.X,
            left.W * right.Z + left.X * right.Y - left.Y * right.X + left.Z * right.W,
            left.W * right.W - left.X * right.X - left.Y * right.Y - left.Z * right.Z);
    }
}
