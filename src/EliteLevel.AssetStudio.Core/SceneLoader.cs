using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Core;

/// <summary>A model with its resolved textures, ready for the viewer or an exporter.</summary>
public sealed class LoadedModel
{
    public required AssetEntry Entry { get; init; }
    public required ModelAsset Model { get; init; }
    public required IReadOnlyDictionary<int, TextureAsset> Textures { get; init; }
    public bool MirrorXForGltf { get; init; }

    public int BoneCount => Model.Skeleton?.Bones.Length ?? 0;

    public TextureAsset? Texture(int index) => Textures.GetValueOrDefault(index);
}

public sealed record ClipRef(AssetEntry Entry, AnimationClip Clip, bool SameContainer);

/// <summary>Gathers what a 3D view needs from a plugin: the model, its textures, and clips that fit its skeleton.</summary>
public static class SceneLoader
{
    public static async Task<LoadedModel?> LoadModelAsync(StudioSession session, AssetEntry entry, CancellationToken cancellationToken)
    {
        if (session.Source is not IModelReader models || !models.CanReadModel(entry))
        {
            return null;
        }

        var model = await models.ReadModelAsync(entry, cancellationToken).ConfigureAwait(false);
        var textures = new Dictionary<int, TextureAsset>();
        if (session.Source is IMaterialTextureReader resolver)
        {
            foreach (var index in model.Materials.Select(material => material.TextureIndex).OfType<int>().Distinct())
            {
                var texture = await resolver.ReadMaterialTextureAsync(entry, index, cancellationToken).ConfigureAwait(false);
                if (texture is not null)
                {
                    textures[index] = texture;
                }
            }
        }

        return new LoadedModel
        {
            Entry = entry,
            Model = model,
            Textures = textures,
            MirrorXForGltf = session.Source is IExportConventions { MirrorXForGltf: true }
        };
    }

    /// <summary>
    /// Clips whose bone count matches the skeleton: the same container first, then every other
    /// container. Shared rigs (one human skeleton, hundreds of clips) play this way. A source that
    /// implements <see cref="IClipMatcher"/> picks the clips itself (own clips count as the same container).
    /// </summary>
    public static async Task<IReadOnlyList<ClipRef>> FindClipsAsync(StudioSession session, AssetEntry model, int boneCount, CancellationToken cancellationToken)
    {
        var found = new List<ClipRef>();
        if (boneCount <= 0 || session.Source is not IAnimationReader animations)
        {
            return found;
        }

        if (session.Source is IClipMatcher matcher
            && await matcher.FindClipsForModelAsync(model, cancellationToken).ConfigureAwait(false) is { } matched)
        {
            return matched
                .Select(item => new ClipRef(item.Entry, item.Clip, item.Own))
                .OrderByDescending(item => item.SameContainer)
                .ThenBy(item => item.Clip.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        foreach (var entry in session.Index.Entries.Where(entry => entry.Kind == AssetKind.Animation))
        {
            if (!animations.CanReadAnimation(entry))
            {
                continue;
            }

            foreach (var clip in await animations.ReadAnimationsAsync(entry, cancellationToken).ConfigureAwait(false))
            {
                if (clip.Skeletal && clip.Tracks.Count == boneCount)
                {
                    found.Add(new ClipRef(entry, clip, entry.ContainerPath == model.ContainerPath));
                }
            }
        }

        return found
            .OrderByDescending(item => item.SameContainer)
            .ThenBy(item => item.Clip.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>A skinned model to wear a clip: the same container first, then the first model with that many bones.</summary>
    public static async Task<LoadedModel?> FindModelForClipAsync(StudioSession session, AssetEntry clipEntry, AnimationClip clip, CancellationToken cancellationToken)
    {
        if (session.Source is not IModelReader models || !clip.Skeletal)
        {
            return null;
        }

        if (session.Source is IClipMatcher matcher
            && await matcher.FindModelForClipAsync(clipEntry, cancellationToken).ConfigureAwait(false) is { } wearer)
        {
            return wearer.Model is null ? null : await LoadModelAsync(session, wearer.Model, cancellationToken).ConfigureAwait(false);
        }

        if (clip.Tracks.Count == 0)
        {
            return null;
        }

        var candidates = session.Index.Entries
            .Where(entry => entry.Kind == AssetKind.Model)
            .OrderByDescending(entry => entry.ContainerPath == clipEntry.ContainerPath);
        foreach (var entry in candidates)
        {
            if (!models.CanReadModel(entry))
            {
                continue;
            }

            var model = await models.ReadModelAsync(entry, cancellationToken).ConfigureAwait(false);
            if (model.Skeleton?.Bones.Length == clip.Tracks.Count && model.Skin is not null && model.Vertices.Length > 0)
            {
                return await LoadModelAsync(session, entry, cancellationToken).ConfigureAwait(false);
            }
        }

        return null;
    }
}
