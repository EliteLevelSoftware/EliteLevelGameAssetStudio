namespace EliteLevel.AssetStudio.PluginApi;

/// <summary>Engine-neutral geometry and clips. Plugins fill these; the host views them.</summary>
public readonly record struct Vec2(float X, float Y);

public readonly record struct Vec3(float X, float Y, float Z)
{
    public static Vec3 Zero => new(0, 0, 0);
}

public readonly record struct Vec4(float X, float Y, float Z, float W);

public readonly record struct Quat(float X, float Y, float Z, float W)
{
    public static Quat Identity => new(0, 0, 0, 1);
}

public enum BlendMode
{
    Unknown = 0,
    Opaque,
    Alpha,
    Additive,
    ReverseSubtract
}

public sealed record MeshVertex(Vec3 Position, Vec3 Normal, Vec2 Uv, Vec4 Color);

public sealed record MeshSurface(string Name, int[] Indices, int MaterialIndex, bool Collision);

public sealed record MaterialSlot(
    string Name,
    int? TextureIndex,
    BlendMode Blend,
    float AppliedVertexColorScale,
    string? Note);

public sealed record ModelAsset(
    string Name,
    MeshVertex[] Vertices,
    MeshSurface[] Surfaces,
    MaterialSlot[] Materials,
    Skeleton? Skeleton,
    VertexSkin[]? Skin,
    string? Note);

public sealed record Bone(int Index, int Parent, string Name, Vec3 BindWorld, Vec3 BindLocal);

public sealed record Skeleton(Bone[] Bones);

/// <summary>Four influences, highest weight first. Unused slots are joint 0 and weight 0.</summary>
public sealed record VertexSkin(int Joint0, int Joint1, int Joint2, int Joint3, float Weight0, float Weight1, float Weight2, float Weight3);

public sealed record TextureAsset(
    string Name,
    int Width,
    int Height,
    int FrameCount,
    byte[]? Rgba,
    bool Decoded,
    string Format,
    uint? ExternalFile,
    string? Note);

public sealed record AnimationSample(Vec3? Translation, Quat Rotation);

public sealed record AnimationTrack(int Bone, string BoneName, IReadOnlyList<AnimationSample> Samples);

public sealed record AnimationClip(
    string Name,
    int FrameCount,
    float FramesPerSecond,
    bool FrameRateInferred,
    bool Skeletal,
    IReadOnlyList<AnimationTrack> Tracks,
    uint SkinReference);

public sealed record MapAsset(string Name, int NodeCount, int ZoneLeafCount, string? Note);

public interface IModelReader
{
    bool CanReadModel(AssetEntry entry);

    ValueTask<ModelAsset> ReadModelAsync(AssetEntry entry, CancellationToken cancellationToken);
}

public interface ITextureReader
{
    bool CanReadTexture(AssetEntry entry);

    ValueTask<TextureAsset> ReadTextureAsync(AssetEntry entry, CancellationToken cancellationToken);
}

public interface IAnimationReader
{
    bool CanReadAnimation(AssetEntry entry);

    ValueTask<IReadOnlyList<AnimationClip>> ReadAnimationsAsync(AssetEntry entry, CancellationToken cancellationToken);
}

public interface IMapReader
{
    bool CanReadMap(AssetEntry entry);

    ValueTask<MapAsset> ReadMapAsync(AssetEntry entry, CancellationToken cancellationToken);
}

/// <summary>Optional. Resolves a material's TextureIndex for a model the same source returned.</summary>
public interface IMaterialTextureReader
{
    ValueTask<TextureAsset?> ReadMaterialTextureAsync(AssetEntry model, int textureIndex, CancellationToken cancellationToken);
}

/// <summary>Optional. Coordinate conventions the host applies when it writes a plugin's geometry to glTF.</summary>
public interface IExportConventions
{
    /// <summary>True when the engine's space is mirrored in X against glTF's (Eurocom, for example).</summary>
    bool MirrorXForGltf { get; }
}

/// <summary>A clip already in a model's bone order, found by <see cref="IClipMatcher"/>.</summary>
/// <param name="Own">True for the model's own clips (the same container, or clip sets made for that character).</param>
public sealed record MatchedClip(AssetEntry Entry, AnimationClip Clip, bool Own);

/// <summary>The model <see cref="IClipMatcher"/> picked to wear a clip, or none (<see cref="Model"/> null).</summary>
public sealed record ClipWearer(AssetEntry? Model);

/// <summary>
/// Optional. Pairs models and clips for engines whose rigs share bones by name rather than by bone count, so
/// one clip set plays on several skeletons. Either method returns null to let the host match by bone count.
/// </summary>
public interface IClipMatcher
{
    /// <summary>Clips that fit the model, with tracks in the model's bone order. Clips may decode their tracks lazily.</summary>
    ValueTask<IReadOnlyList<MatchedClip>?> FindClipsForModelAsync(AssetEntry model, CancellationToken cancellationToken);

    /// <summary>A model whose skeleton is the bone order <see cref="IAnimationReader"/> returned for this clip entry.</summary>
    ValueTask<ClipWearer?> FindModelForClipAsync(AssetEntry clip, CancellationToken cancellationToken);
}
