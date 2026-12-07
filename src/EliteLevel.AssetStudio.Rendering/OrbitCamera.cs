using System.Numerics;

namespace EliteLevel.AssetStudio.Rendering;

/// <summary>Turntable camera around a target. Y is up.</summary>
public sealed class OrbitCamera
{
    public Vector3 Target { get; set; }

    /// <summary>Radians around Y. 0 looks down -Z from +Z.</summary>
    public float Yaw { get; set; } = MathF.PI / 5f;

    /// <summary>Radians above the horizon, clamped to just short of the poles.</summary>
    public float Pitch { get; set; } = 0.3f;

    public float Distance { get; set; } = 5f;

    public float FieldOfView { get; set; } = MathF.PI / 4f;

    public float Radius { get; private set; } = 1f;

    public Vector3 Eye
    {
        get
        {
            var pitch = Math.Clamp(Pitch, -1.55f, 1.55f);
            var direction = new Vector3(MathF.Sin(Yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(Yaw) * MathF.Cos(pitch));
            return Target + direction * Distance;
        }
    }

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Eye, Target, Vector3.UnitY);

    public Matrix4x4 Projection(float aspect)
    {
        var near = Math.Max(Distance * 0.01f, Radius * 0.001f);
        var far = Distance + Radius * 4f + near;
        return Matrix4x4.CreatePerspectiveFieldOfView(FieldOfView, Math.Max(aspect, 0.01f), near, far);
    }

    /// <summary>Points the camera at the box and backs off so the whole box fits.</summary>
    public void Frame(Vector3 min, Vector3 max)
    {
        Target = (min + max) / 2f;
        Radius = Math.Max((max - min).Length() / 2f, 1e-3f);
        Distance = Radius / MathF.Tan(FieldOfView / 2f) * 0.95f;
    }

    public void Orbit(float deltaYaw, float deltaPitch)
    {
        Yaw += deltaYaw;
        Pitch = Math.Clamp(Pitch + deltaPitch, -1.55f, 1.55f);
    }

    public void Zoom(float factor) => Distance = Math.Clamp(Distance * factor, Radius * 0.02f, Radius * 50f);

    /// <summary>Moves the target in the view plane. Deltas are fractions of the viewport height.</summary>
    public void Pan(float dx, float dy)
    {
        var forward = Vector3.Normalize(Target - Eye);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var up = Vector3.Cross(right, forward);
        var scale = 2f * Distance * MathF.Tan(FieldOfView / 2f);
        Target += (-right * dx + up * dy) * scale;
    }
}
