using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Geometry;

public static class Quaternions
{
    public static Quat FromXyz(float x, float y, float z, bool negativeW)
    {
        var squared = 1f - (x * x + y * y + z * z);
        var w = squared > 0f ? MathF.Sqrt(squared) : 0f;
        if (negativeW)
        {
            w = -w;
        }

        return Normalize(new Quat(x, y, z, w));
    }

    public static Quat Normalize(Quat value)
    {
        var length = MathF.Sqrt(value.X * value.X + value.Y * value.Y + value.Z * value.Z + value.W * value.W);
        if (length < 1e-8f)
        {
            return Quat.Identity;
        }

        return new Quat(value.X / length, value.Y / length, value.Z / length, value.W / length);
    }

    public static Quat WithContinuousSign(Quat previous, Quat next)
    {
        var dot = previous.X * next.X + previous.Y * next.Y + previous.Z * next.Z + previous.W * next.W;
        return dot < 0f ? new Quat(-next.X, -next.Y, -next.Z, -next.W) : next;
    }

    public static Vec3 Rotate(Quat rotation, Vec3 point)
    {
        var qx = rotation.X;
        var qy = rotation.Y;
        var qz = rotation.Z;
        var tx = 2f * (qy * point.Z - qz * point.Y);
        var ty = 2f * (qz * point.X - qx * point.Z);
        var tz = 2f * (qx * point.Y - qy * point.X);
        return new Vec3(
            point.X + rotation.W * tx + (qy * tz - qz * ty),
            point.Y + rotation.W * ty + (qz * tx - qx * tz),
            point.Z + rotation.W * tz + (qx * ty - qy * tx));
    }
}
