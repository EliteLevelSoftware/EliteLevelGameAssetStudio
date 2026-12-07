using System.Numerics;
using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Rendering;

/// <summary>A model's vertices after the pose is applied, plus bone positions for the skeleton overlay.</summary>
public sealed class PosedModel
{
    public required Vector3[] Positions { get; init; }
    public required Vector3[] Normals { get; init; }
    public required Vector3[] BonePositions { get; init; }
    public required int[] BoneParents { get; init; }

    /// <summary>Bones to leave out of the skeleton overlay: non-root helpers with no bind position.</summary>
    public bool[] HiddenBones { get; init; } = [];
}

/// <summary>
/// Linear blend skinning with a translation-only bind: each bone's skin matrix is
/// world(pose) × translate(-bind world). Bones without a track keep their bind offset.
/// </summary>
public static class Posing
{
    public static Matrix4x4[] BoneWorlds(Skeleton skeleton, IReadOnlyList<BonePose>? pose)
    {
        var bones = skeleton.Bones;
        var byBone = new Dictionary<int, BonePose>();
        if (pose is not null)
        {
            foreach (var item in pose)
            {
                byBone[item.Bone] = item;
            }
        }

        var worlds = new Matrix4x4[bones.Length];
        for (var i = 0; i < bones.Length; i++)
        {
            var bone = bones[i];
            var parent = bone.Parent >= 0 && bone.Parent < i ? bone.Parent : -1;
            var offset = parent < 0 ? ToVector(bone.BindWorld) : ToVector(bone.BindWorld) - ToVector(bones[parent].BindWorld);
            var rotation = Quaternion.Identity;
            if (byBone.TryGetValue(bone.Index, out var sample))
            {
                rotation = Quaternion.Normalize(new Quaternion(sample.Rotation.X, sample.Rotation.Y, sample.Rotation.Z, sample.Rotation.W));
                if (sample.HasTranslation)
                {
                    offset = ToVector(sample.Translation);
                }
            }

            var local = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(offset);
            worlds[i] = parent < 0 ? local : local * worlds[parent];
        }

        return worlds;
    }

    public static PosedModel Pose(ModelAsset model, IReadOnlyList<BonePose>? pose)
    {
        var count = model.Vertices.Length;
        var positions = new Vector3[count];
        var normals = new Vector3[count];
        var skeleton = model.Skeleton;
        if (skeleton is null || model.Skin is null || model.Skin.Length != count || skeleton.Bones.Length == 0)
        {
            for (var i = 0; i < count; i++)
            {
                positions[i] = ToVector(model.Vertices[i].Position);
                normals[i] = ToVector(model.Vertices[i].Normal);
            }

            return new PosedModel
            {
                Positions = positions,
                Normals = normals,
                BonePositions = skeleton?.Bones.Select(bone => ToVector(bone.BindWorld)).ToArray() ?? [],
                BoneParents = skeleton?.Bones.Select(bone => bone.Parent).ToArray() ?? [],
                HiddenBones = skeleton is null ? [] : HelperBones(skeleton, model.Skin)
            };
        }

        var worlds = BoneWorlds(skeleton, pose);
        var skins = new Matrix4x4[worlds.Length];
        for (var i = 0; i < worlds.Length; i++)
        {
            skins[i] = Matrix4x4.CreateTranslation(-ToVector(skeleton.Bones[i].BindWorld)) * worlds[i];
        }

        for (var i = 0; i < count; i++)
        {
            var vertex = model.Vertices[i];
            var skin = model.Skin[i];
            var p = ToVector(vertex.Position);
            var sum = Vector3.Zero;
            var total = 0f;
            Accumulate(skins, skin.Joint0, skin.Weight0, p, ref sum, ref total);
            Accumulate(skins, skin.Joint1, skin.Weight1, p, ref sum, ref total);
            Accumulate(skins, skin.Joint2, skin.Weight2, p, ref sum, ref total);
            Accumulate(skins, skin.Joint3, skin.Weight3, p, ref sum, ref total);
            positions[i] = total > 0f ? sum / total : p;
            var first = skin.Joint0 >= 0 && skin.Joint0 < skins.Length ? skins[skin.Joint0] : Matrix4x4.Identity;
            normals[i] = Vector3.TransformNormal(ToVector(vertex.Normal), first);
        }

        return new PosedModel
        {
            Positions = positions,
            Normals = normals,
            BonePositions = worlds.Select(world => world.Translation).ToArray(),
            BoneParents = skeleton.Bones.Select(bone => bone.Parent).ToArray(),
            HiddenBones = HelperBones(skeleton, model.Skin)
        };
    }

    /// <summary>
    /// Non-root bones with no bind position, and leaf bones no vertex is weighted to (props and
    /// attach points that shared-rig clips tend to fling away from the body).
    /// </summary>
    private static bool[] HelperBones(Skeleton skeleton, VertexSkin[]? skin)
    {
        var bones = skeleton.Bones;
        var hidden = new bool[bones.Length];
        var weighted = new bool[bones.Length];
        var hasChild = new bool[bones.Length];
        foreach (var bone in bones)
        {
            if (bone.Parent >= 0 && bone.Parent < bones.Length)
            {
                hasChild[bone.Parent] = true;
            }
        }

        if (skin is not null)
        {
            foreach (var item in skin)
            {
                Mark(weighted, item.Joint0, item.Weight0);
                Mark(weighted, item.Joint1, item.Weight1);
                Mark(weighted, item.Joint2, item.Weight2);
                Mark(weighted, item.Joint3, item.Weight3);
            }
        }

        for (var i = 0; i < bones.Length; i++)
        {
            var bone = bones[i];
            hidden[i] = bone.Parent >= 0 && (ToVector(bone.BindWorld) == Vector3.Zero || (skin is not null && !hasChild[i] && !weighted[i]));
        }

        return hidden;
    }

    private static void Mark(bool[] weighted, int joint, float weight)
    {
        if (weight > 0f && joint >= 0 && joint < weighted.Length)
        {
            weighted[joint] = true;
        }
    }

    public static Vector3 ToVector(Vec3 value) => new(value.X, value.Y, value.Z);

    private static void Accumulate(Matrix4x4[] skins, int joint, float weight, Vector3 position, ref Vector3 sum, ref float total)
    {
        if (weight <= 0f || joint < 0 || joint >= skins.Length)
        {
            return;
        }

        sum += Vector3.Transform(position, skins[joint]) * weight;
        total += weight;
    }
}
