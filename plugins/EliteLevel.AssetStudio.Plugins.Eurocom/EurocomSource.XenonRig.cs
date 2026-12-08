using System.Collections;
using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

/// <summary>
/// Xbox 360 skeletons, skin weights and clips. An entity wears the skin that lists it; clips name the skin
/// they were made on and are matched to other skeletons by bone hash, since one clip set drives several rigs.
/// </summary>
public sealed partial class EurocomSource : IClipMatcher
{
    /// <summary>
    /// Share of bones two rigs must have in common (of the smaller rig) for a clip made on one to be offered on
    /// the other. Characters share about three quarters of the generic human rig (fingers and face differ).
    /// </summary>
    private const double ClipOverlap = 0.7;

    /// <summary>Share of an entity's bones a skin must hold to stand in when no skin lists the entity.</summary>
    private const double SkinOverlap = 0.8;

    private readonly object _rigLock = new();
    private readonly Dictionary<uint, List<string>> _xenonSkinsByHash = [];
    private readonly Dictionary<uint, List<string>> _xenonModelsByHash = [];
    private readonly List<AssetEntry> _xenonClips = [];
    private readonly Dictionary<string, XenonSkinData?> _skinCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XenonClipInfo?> _clipInfoCache = new(StringComparer.Ordinal);
    private Dictionary<uint, string>? _skinByEntity;

    private static void AddToIndex(Dictionary<uint, List<string>> index, uint hash, string id)
    {
        if (!index.TryGetValue(hash, out var list))
        {
            index[hash] = list = [];
        }

        list.Add(id);
    }

    private bool IsXenonClip(string id) => _xenonResources.TryGetValue(id, out var item) && item.Resource.Kind == XenonEdb.ClipKind;

    /// <summary>A model's skeleton and weights from its entity's skin streams and the skin that lists the entity.</summary>
    private (Skeleton? Skeleton, VertexSkin[]? Skin, string Note) XenonRig(string owner, uint entity, XenonMesh mesh, List<MeshVertex> vertices)
    {
        if (mesh.Skin is null)
        {
            return (null, null, $"{mesh.BoneCount} bones not applied");
        }

        var skin = SkinForEntity(owner, entity) ?? SkinByOverlap(owner, mesh.Skin.BoneHashes);
        if (skin is null)
        {
            return (null, null, $"{mesh.BoneCount} bones, no skin on the disc fits this entity");
        }

        // Entity bones map to skin bones by hash. A few (cloth and hair helpers) are not in the skin; they
        // fold into the skin bone nearest the vertices they move.
        var entityBones = mesh.Skin.BoneHashes;
        var map = entityBones.Select(skin.IndexOf).ToArray();
        if (mesh.Skin.Candidates is { } candidates)
        {
            map[0] = candidates.Select(skin.IndexOf).FirstOrDefault(index => index >= 0, -1);
        }
        var missing = Enumerable.Range(0, map.Length).Where(index => map[index] < 0).ToList();
        var folded = 0;
        if (missing.Count > 0)
        {
            var sums = new (double X, double Y, double Z, double W)[map.Length];
            for (var v = 0; v < mesh.Positions.Length; v++)
            {
                for (var k = 0; k < 4; k++)
                {
                    var joint = mesh.Skin.Joints[(v * 4) + k];
                    var weight = mesh.Skin.Weights[(v * 4) + k];
                    if (weight > 0 && map[joint] < 0)
                    {
                        var p = mesh.Positions[v];
                        sums[joint] = (sums[joint].X + (p.X * weight), sums[joint].Y + (p.Y * weight), sums[joint].Z + (p.Z * weight), sums[joint].W + weight);
                    }
                }
            }

            foreach (var index in missing)
            {
                var (x, y, z, w) = sums[index];
                if (w > 0)
                {
                    folded++;
                    x /= w;
                    y /= w;
                    z /= w;
                }

                var best = 0;
                var bestDistance = double.MaxValue;
                for (var b = 0; b < skin.Bones.Length; b++)
                {
                    var bind = skin.Bones[b].World;
                    var distance = ((bind.X - x) * (bind.X - x)) + ((bind.Y - y) * (bind.Y - y)) + ((bind.Z - z) * (bind.Z - z));
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        best = b;
                    }
                }

                map[index] = best;
            }
        }

        var weights = new VertexSkin[vertices.Count];
        var influences = new Influence[4];
        for (var v = 0; v < weights.Length; v++)
        {
            for (var k = 0; k < 4; k++)
            {
                influences[k] = new Influence(map[mesh.Skin.Joints[(v * 4) + k]], mesh.Skin.Weights[(v * 4) + k]);
            }

            var (j0, j1, j2, j3, w0, w1, w2, w3) = SkinWeights.TopFour(influences);
            weights[v] = new VertexSkin(j0, j1, j2, j3, w0, w1, w2, w3);
        }

        var note = $"{skin.Bones.Length}-bone skeleton";
        if (folded > 0)
        {
            note += $", {folded} helper bones not in the skin folded into the nearest bone";
        }

        return (skin.ToSkeleton(), weights, note);
    }

    /// <summary>The skin that lists the entity: one in the same EDB first, then any on the disc.</summary>
    private XenonSkinData? SkinForEntity(string owner, uint entity)
    {
        foreach (var resource in _xenonFiles[owner].Resources.Where(item => item.Kind == XenonEdb.SkinKind))
        {
            var skin = SkinById(SkinId(owner, resource));
            if (skin is not null && skin.Entities.Contains(entity))
            {
                return skin;
            }
        }

        lock (_rigLock)
        {
            if (_skinByEntity is null)
            {
                _skinByEntity = [];
                foreach (var id in _xenonSkinsByHash.Values.SelectMany(list => list))
                {
                    foreach (var hash in SkinById(id)?.Entities ?? [])
                    {
                        _skinByEntity.TryAdd(hash, id);
                    }
                }
            }
        }

        return _skinByEntity.TryGetValue(entity, out var found) ? SkinById(found) : null;
    }

    /// <summary>
    /// For an entity no skin lists: the skin holding the most of its bones (at least 80%), in the same EDB first.
    /// </summary>
    private XenonSkinData? SkinByOverlap(string owner, uint[] bones)
    {
        var wanted = bones.Where(hash => hash != 0).Distinct().ToArray();
        if (wanted.Length < 2)
        {
            return null;
        }

        XenonSkinData? best = null;
        var bestCount = (int)Math.Ceiling(wanted.Length * SkinOverlap) - 1;
        var ids = _xenonSkinsByHash.Values.SelectMany(list => list).OrderByDescending(id => Owner(id) == owner).ThenBy(id => id, StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (SkinById(id) is not { } skin)
            {
                continue;
            }

            var count = wanted.Count(hash => skin.IndexOf(hash) >= 0);
            if (count > bestCount)
            {
                best = skin;
                bestCount = count;
                if (count == wanted.Length)
                {
                    break;
                }
            }
        }

        return best;
    }

    private string SkinId(string owner, XenonResource resource) => owner + "#res" + resource.List.ToString("x2") + "-" + resource.Index;

    private XenonSkinData? SkinById(string id)
    {
        lock (_rigLock)
        {
            if (_skinCache.TryGetValue(id, out var cached))
            {
                return cached;
            }
        }

        XenonSkinData? skin = null;
        if (_xenonResources.TryGetValue(id, out var item))
        {
            try
            {
                skin = XenonSkin.Read(LoadXenon(item.Owner, item.Resource));
            }
            catch (Exception ex) when (IsDecodeFailure(ex))
            {
                skin = null;
            }
        }

        lock (_rigLock)
        {
            _skinCache[id] = skin;
        }

        return skin;
    }

    /// <summary>The skin with this hash; one in <paramref name="near"/> (an EDB id) first when several share it.</summary>
    private XenonSkinData? SkinByHash(uint hash, string? near = null)
    {
        if (!_xenonSkinsByHash.TryGetValue(hash, out var ids))
        {
            return null;
        }

        foreach (var id in ids.OrderByDescending(id => near is not null && Owner(id) == near))
        {
            if (SkinById(id) is { } skin)
            {
                return skin;
            }
        }

        return null;
    }

    /// <summary>A clip's header, read from the start of the resource so listing every clip stays cheap.</summary>
    private XenonClipInfo? ClipInfo(string id)
    {
        lock (_rigLock)
        {
            if (_clipInfoCache.TryGetValue(id, out var cached))
            {
                return cached;
            }
        }

        var (owner, resource) = _xenonResources[id];
        XenonClipInfo? info = null;
        try
        {
            var stored = _xenonFiles[owner].Read(resource.Offset, Math.Min(resource.StoredSize, Edl.HeaderSize + XenonAnimation.InfoPrefix + 0x800));
            try
            {
                info = XenonAnimation.ReadInfo(Edl.IsBlock(stored) ? Edl.Decode(stored, XenonAnimation.InfoPrefix) : stored);
            }
            catch (InvalidDataException) when (stored.Length < resource.StoredSize)
            {
                info = null;
            }

            info ??= XenonAnimation.ReadInfo(LoadXenon(owner, resource));
        }
        catch (Exception ex) when (IsDecodeFailure(ex))
        {
            info = null;
        }

        lock (_rigLock)
        {
            _clipInfoCache[id] = info;
        }

        return info;
    }

    private XenonClipData ReadXenonClipData(string id)
    {
        var (owner, resource) = _xenonResources[id];
        return XenonAnimation.Decode(LoadXenon(owner, resource));
    }

    /// <summary>A clip entry on its own: tracks in the order of the skin it was made on.</summary>
    private AnimationClip ReadXenonClip(AssetEntry entry)
    {
        var data = ReadXenonClipData(entry.Id);
        var skin = SkinByHash(data.Info.SkinReference, Owner(entry.Id));
        return skin is not null
            ? XenonAnimation.ToClip(entry.Name, data, skin.Bones.Length, skin.IndexOf)
            : XenonAnimation.ToClip(entry.Name, data, data.BoneHashes.Length, hash => Array.IndexOf(data.BoneHashes, hash));
    }

    public ValueTask<IReadOnlyList<MatchedClip>?> FindClipsForModelAsync(AssetEntry model, CancellationToken cancellationToken)
    {
        if (!_xenonResources.TryGetValue(model.Id, out var item) || item.Resource.Kind != XenonEdb.EntityKind)
        {
            return ValueTask.FromResult<IReadOnlyList<MatchedClip>?>(null);
        }

        var found = new List<MatchedClip>();
        var skin = SkinForEntity(item.Owner, item.Resource.Hash);
        if (skin is null)
        {
            return ValueTask.FromResult<IReadOnlyList<MatchedClip>?>(found);
        }

        var character = Character(_xenonFiles[item.Owner].Name);
        var fits = new Dictionary<uint, bool>();
        foreach (var clip in _xenonClips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ClipInfo(clip.Id) is not { } info)
            {
                continue;
            }

            if (!fits.TryGetValue(info.SkinReference, out var fit))
            {
                var made = SkinByHash(info.SkinReference, item.Owner);
                fit = fits[info.SkinReference] = made is not null
                    && made.Bones.Count(bone => skin.IndexOf(bone.Hash) >= 0) >= Math.Min(made.Bones.Length, skin.Bones.Length) * ClipOverlap;
            }

            if (!fit)
            {
                continue;
            }

            var owner = Owner(clip.Id);
            var own = owner == item.Owner || (character.Length > 0 && Character(_xenonFiles[owner].Name) == character);
            var tracks = new LazyTracks(() => XenonAnimation.ToClip(clip.Name, ReadXenonClipData(clip.Id), skin.Bones.Length, skin.IndexOf).Tracks);
            var frames = Math.Max(1, info.Frames);
            found.Add(new MatchedClip(clip, new AnimationClip(clip.Name, frames, info.FramesPerSecond > 0 ? info.FramesPerSecond : 30f, info.FramesPerSecond == 0, true, tracks, info.SkinReference), own));
        }

        return ValueTask.FromResult<IReadOnlyList<MatchedClip>?>(found);
    }

    public ValueTask<ClipWearer?> FindModelForClipAsync(AssetEntry clip, CancellationToken cancellationToken)
    {
        if (!IsXenonClip(clip.Id))
        {
            return ValueTask.FromResult<ClipWearer?>(null);
        }

        var owner = Owner(clip.Id);
        var info = ClipInfo(clip.Id);
        var skin = info is null ? null : SkinByHash(info.SkinReference, owner);
        if (skin is null)
        {
            return ValueTask.FromResult<ClipWearer?>(new ClipWearer(null));
        }

        var character = Character(_xenonFiles[owner].Name);
        var models = skin.Entities
            .SelectMany(hash => _xenonModelsByHash.GetValueOrDefault(hash) ?? [])
            .Distinct()
            .OrderByDescending(id => Owner(id) == owner)
            .ThenByDescending(id => character.Length > 0 && Character(_xenonFiles[Owner(id)].Name) == character)
            // A character is several entities (body, head, props); the biggest is the body.
            .ThenByDescending(id => _xenonResources[id].Resource.DecodedSize)
            .ThenBy(id => id, StringComparer.Ordinal);
        foreach (var id in models)
        {
            // The wearer must actually have this skin, or the clip's bone order would not fit it.
            var (modelOwner, resource) = _xenonResources[id];
            if (SkinForEntity(modelOwner, resource.Hash) is { } worn && worn.Bones.Length == skin.Bones.Length && worn.Bones.Select(bone => bone.Hash).SequenceEqual(skin.Bones.Select(bone => bone.Hash)))
            {
                var entry = _entries.FirstOrDefault(item => item.Id == id);
                if (entry is not null)
                {
                    return ValueTask.FromResult<ClipWearer?>(new ClipWearer(entry));
                }
            }
        }

        return ValueTask.FromResult<ClipWearer?>(new ClipWearer(null));
    }

    /// <summary>The character a file belongs to: "jack" for jack_bp and jack_an_set1.</summary>
    private static string Character(string stem)
    {
        var cut = stem.IndexOf('_');
        return cut > 0 ? stem[..cut].ToLowerInvariant() : "";
    }

    /// <summary>Clip tracks decoded on first use, so offering hundreds of clips costs only their headers.</summary>
    private sealed class LazyTracks(Func<IReadOnlyList<AnimationTrack>> decode) : IReadOnlyList<AnimationTrack>
    {
        private IReadOnlyList<AnimationTrack>? _tracks;

        private IReadOnlyList<AnimationTrack> Tracks => _tracks ??= decode();

        public AnimationTrack this[int index] => Tracks[index];

        public int Count => Tracks.Count;

        public IEnumerator<AnimationTrack> GetEnumerator() => Tracks.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
