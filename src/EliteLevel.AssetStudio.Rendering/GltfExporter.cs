using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using EliteLevel.AssetStudio.Geometry;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Rendering;

public sealed record GltfExportOptions
{
    /// <summary>Negate X (and mirror rotations) on the way out, for engines whose space is mirrored against glTF's.</summary>
    public bool MirrorX { get; init; }

    public bool IncludeCollision { get; init; }

    public string Generator { get; init; } = "EliteLevel Game Asset Studio";
}

/// <summary>
/// Writes a model, its textures, its skin and any clips as one binary glTF 2.0 (.glb).
/// Joints use a translation-only bind: joint translation = bind world - parent bind world,
/// inverse bind = translate(-bind world).
/// </summary>
public static class GltfExporter
{
    public static byte[] ExportGlb(ModelAsset model, Func<int, TextureAsset?> textures, IReadOnlyList<AnimationClip> clips, GltfExportOptions? options = null)
    {
        options ??= new GltfExportOptions();
        var writer = new Writer(options.MirrorX);
        var root = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = options.Generator }
        };

        var surfaces = model.Surfaces.Where(surface => options.IncludeCollision || !surface.Collision).ToArray();
        var count = model.Vertices.Length;
        var positions = new Vector3[count];
        var normals = new Vector3[count];
        var uvs = new Vector2[count];
        var colors = new Vector4[count];
        for (var i = 0; i < count; i++)
        {
            var vertex = model.Vertices[i];
            positions[i] = writer.Point(Posing.ToVector(vertex.Position));
            var normal = writer.Point(Posing.ToVector(vertex.Normal));
            normals[i] = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitY;
            uvs[i] = new Vector2(vertex.Uv.X, vertex.Uv.Y);
            colors[i] = Vector4.Clamp(new Vector4(vertex.Color.X, vertex.Color.Y, vertex.Color.Z, vertex.Color.W), Vector4.Zero, Vector4.One);
        }

        var attributes = new JsonObject
        {
            ["POSITION"] = writer.Vec3Accessor(positions, withBounds: true),
            ["NORMAL"] = writer.Vec3Accessor(normals, withBounds: false),
            ["TEXCOORD_0"] = writer.Vec2Accessor(uvs),
            ["COLOR_0"] = writer.Vec4Accessor(colors, vertex: true)
        };

        var skinned = model.Skeleton is { Bones.Length: > 0 } && model.Skin is not null && model.Skin.Length == count;
        if (skinned)
        {
            attributes["JOINTS_0"] = writer.JointsAccessor(model.Skin!, model.Skeleton!.Bones.Length);
            attributes["WEIGHTS_0"] = writer.WeightsAccessor(model.Skin!);
        }

        var materials = new JsonArray();
        var images = new JsonArray();
        var textureArray = new JsonArray();
        var materialFor = new Dictionary<int, int>();
        var textureFor = new Dictionary<int, int>();
        var primitives = new JsonArray();
        foreach (var surface in surfaces)
        {
            if (surface.Indices.Length < 3)
            {
                continue;
            }

            if (!materialFor.TryGetValue(surface.MaterialIndex, out var materialIndex))
            {
                var slot = surface.MaterialIndex >= 0 && surface.MaterialIndex < model.Materials.Length ? model.Materials[surface.MaterialIndex] : null;
                var pbr = new JsonObject { ["metallicFactor"] = 0, ["roughnessFactor"] = 1 };
                var material = new JsonObject { ["name"] = slot?.Name ?? "material", ["pbrMetallicRoughness"] = pbr, ["doubleSided"] = true };
                if (slot?.TextureIndex is int textureIndex && textures(textureIndex) is { Decoded: true, Rgba: not null } texture && texture.Width > 0 && texture.Height > 0)
                {
                    if (!textureFor.TryGetValue(textureIndex, out var gltfTexture))
                    {
                        var png = PngWriter.Encode(texture.Rgba, texture.Width, texture.Height);
                        images.Add(new JsonObject { ["name"] = texture.Name, ["mimeType"] = "image/png", ["bufferView"] = writer.View(png, target: null) });
                        gltfTexture = textureArray.Count;
                        textureArray.Add(new JsonObject { ["source"] = images.Count - 1 });
                        textureFor[textureIndex] = gltfTexture;
                    }

                    pbr["baseColorTexture"] = new JsonObject { ["index"] = gltfTexture };
                    if (HasCutout(texture))
                    {
                        material["alphaMode"] = "MASK";
                        material["alphaCutoff"] = 0.5;
                    }
                }

                materialIndex = materials.Count;
                materials.Add(material);
                materialFor[surface.MaterialIndex] = materialIndex;
            }

            var indices = writer.MirrorX ? Flip(surface.Indices) : surface.Indices;
            primitives.Add(new JsonObject
            {
                ["attributes"] = attributes.DeepClone(),
                ["indices"] = writer.IndexAccessor(indices, count),
                ["material"] = materialIndex,
                ["mode"] = 4
            });
        }

        var nodes = new JsonArray();
        var meshNode = new JsonObject { ["name"] = model.Name, ["mesh"] = 0 };
        nodes.Add(meshNode);
        var sceneNodes = new JsonArray { 0 };
        var jointBase = -1;
        if (skinned)
        {
            var bones = model.Skeleton!.Bones;
            jointBase = nodes.Count;
            var children = new List<int>[bones.Length];
            var roots = new List<int>();
            for (var i = 0; i < bones.Length; i++)
            {
                children[i] = [];
            }

            for (var i = 0; i < bones.Length; i++)
            {
                var parent = bones[i].Parent;
                if (parent >= 0 && parent < i)
                {
                    children[parent].Add(i);
                }
                else
                {
                    roots.Add(i);
                }
            }

            for (var i = 0; i < bones.Length; i++)
            {
                var parent = bones[i].Parent;
                var world = Posing.ToVector(bones[i].BindWorld);
                var local = parent >= 0 && parent < i ? world - Posing.ToVector(bones[parent].BindWorld) : world;
                var node = new JsonObject { ["name"] = bones[i].Name, ["translation"] = Array3(writer.Point(local)) };
                if (children[i].Count > 0)
                {
                    node["children"] = new JsonArray(children[i].Select(child => (JsonNode)(jointBase + child)).ToArray());
                }

                nodes.Add(node);
            }

            var inverseBinds = bones.Select(bone => Matrix4x4.CreateTranslation(-writer.Point(Posing.ToVector(bone.BindWorld)))).ToArray();
            var skin = new JsonObject
            {
                ["joints"] = new JsonArray(Enumerable.Range(jointBase, bones.Length).Select(index => (JsonNode)index).ToArray()),
                ["inverseBindMatrices"] = writer.MatrixAccessor(inverseBinds)
            };
            if (roots.Count == 1)
            {
                skin["skeleton"] = jointBase + roots[0];
                sceneNodes.Add(jointBase + roots[0]);
            }
            else
            {
                var holder = nodes.Count;
                nodes.Add(new JsonObject { ["name"] = "skeleton_root", ["children"] = new JsonArray(roots.Select(r => (JsonNode)(jointBase + r)).ToArray()) });
                skin["skeleton"] = holder;
                sceneNodes.Add(holder);
            }

            root["skins"] = new JsonArray { skin };
            meshNode["skin"] = 0;
        }

        root["meshes"] = new JsonArray { new JsonObject { ["name"] = model.Name, ["primitives"] = primitives } };
        if (materials.Count > 0)
        {
            root["materials"] = materials;
        }

        if (images.Count > 0)
        {
            root["images"] = images;
            root["textures"] = textureArray;
            root["samplers"] = new JsonArray { new JsonObject { ["wrapS"] = 10497, ["wrapT"] = 10497 } };
            foreach (var texture in textureArray)
            {
                texture!["sampler"] = 0;
            }
        }

        if (skinned && clips.Count > 0)
        {
            var animations = new JsonArray();
            foreach (var clip in clips.Where(clip => clip.Skeletal && clip.FrameCount > 0))
            {
                var animation = ClipToGltf(writer, clip, model.Skeleton!.Bones.Length, jointBase);
                if (animation is not null)
                {
                    animations.Add(animation);
                }
            }

            if (animations.Count > 0)
            {
                root["animations"] = animations;
            }
        }

        root["nodes"] = nodes;
        root["scenes"] = new JsonArray { new JsonObject { ["name"] = model.Name, ["nodes"] = sceneNodes } };
        root["scene"] = 0;
        return writer.Finish(root);
    }

    private static JsonObject? ClipToGltf(Writer writer, AnimationClip clip, int boneCount, int jointBase)
    {
        var fps = clip.FramesPerSecond > 0 ? clip.FramesPerSecond : 30f;
        var times = Enumerable.Range(0, clip.FrameCount).Select(frame => frame / fps).ToArray();
        var timeAccessor = writer.ScalarAccessor(times);
        var samplers = new JsonArray();
        var channels = new JsonArray();
        foreach (var track in clip.Tracks)
        {
            if (track.Bone < 0 || track.Bone >= boneCount || track.Samples.Count == 0)
            {
                continue;
            }

            var rotations = new Vector4[clip.FrameCount];
            var previous = Quat.Identity;
            for (var frame = 0; frame < clip.FrameCount; frame++)
            {
                var sample = track.Samples[Math.Min(frame, track.Samples.Count - 1)].Rotation;
                sample = frame == 0 ? sample : Quaternions.WithContinuousSign(previous, sample);
                previous = sample;
                rotations[frame] = writer.Rotation(sample);
            }

            samplers.Add(new JsonObject { ["input"] = timeAccessor, ["output"] = writer.Vec4Accessor(rotations), ["interpolation"] = "LINEAR" });
            channels.Add(new JsonObject { ["sampler"] = samplers.Count - 1, ["target"] = new JsonObject { ["node"] = jointBase + track.Bone, ["path"] = "rotation" } });
            if (track.Samples.Any(sample => sample.Translation is not null))
            {
                var translations = new Vector3[clip.FrameCount];
                for (var frame = 0; frame < clip.FrameCount; frame++)
                {
                    var value = track.Samples[Math.Min(frame, track.Samples.Count - 1)].Translation;
                    translations[frame] = value is null ? (frame > 0 ? translations[frame - 1] : Vector3.Zero) : writer.Point(Posing.ToVector(value.Value));
                }

                samplers.Add(new JsonObject { ["input"] = timeAccessor, ["output"] = writer.Vec3Accessor(translations, withBounds: false, vertex: false), ["interpolation"] = "LINEAR" });
                channels.Add(new JsonObject { ["sampler"] = samplers.Count - 1, ["target"] = new JsonObject { ["node"] = jointBase + track.Bone, ["path"] = "translation" } });
            }
        }

        return channels.Count == 0 ? null : new JsonObject { ["name"] = clip.Name, ["samplers"] = samplers, ["channels"] = channels };
    }

    private static bool HasCutout(TextureAsset texture)
    {
        var rgba = texture.Rgba!;
        for (var i = 3; i < rgba.Length; i += 4)
        {
            if (rgba[i] < 128)
            {
                return true;
            }
        }

        return false;
    }

    private static int[] Flip(int[] indices)
    {
        var flipped = new int[indices.Length];
        for (var i = 0; i + 2 < indices.Length; i += 3)
        {
            flipped[i] = indices[i];
            flipped[i + 1] = indices[i + 2];
            flipped[i + 2] = indices[i + 1];
        }

        return flipped;
    }

    private static JsonArray Array3(Vector3 value) => new(value.X, value.Y, value.Z);

    private sealed class Writer(bool mirrorX)
    {
        private readonly MemoryStream _bin = new();
        private readonly JsonArray _views = [];
        private readonly JsonArray _accessors = [];

        public bool MirrorX { get; } = mirrorX;

        public Vector3 Point(Vector3 value) => MirrorX ? new Vector3(-value.X, value.Y, value.Z) : value;

        public Vector4 Rotation(Quat value) => MirrorX ? new Vector4(value.X, -value.Y, -value.Z, value.W) : new Vector4(value.X, value.Y, value.Z, value.W);

        public int View(byte[] data, int? target, int? stride = null)
        {
            while (_bin.Length % 4 != 0)
            {
                _bin.WriteByte(0);
            }

            var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = _bin.Length, ["byteLength"] = data.Length };
            if (target is not null)
            {
                view["target"] = target.Value;
            }

            if (stride is not null)
            {
                view["byteStride"] = stride.Value;
            }

            _bin.Write(data);
            _views.Add(view);
            return _views.Count - 1;
        }

        /// <summary>A float3 accessor; <paramref name="vertex"/> false for animation outputs, whose views must not carry a vertex buffer target.</summary>
        public int Vec3Accessor(Vector3[] values, bool withBounds, bool vertex = true)
        {
            var data = new byte[values.Length * 12];
            for (var i = 0; i < values.Length; i++)
            {
                BitConverter.TryWriteBytes(data.AsSpan(i * 12), values[i].X);
                BitConverter.TryWriteBytes(data.AsSpan(i * 12 + 4), values[i].Y);
                BitConverter.TryWriteBytes(data.AsSpan(i * 12 + 8), values[i].Z);
            }

            var accessor = Accessor(View(data, vertex ? 34962 : null), 5126, values.Length, "VEC3");
            if (withBounds && values.Length > 0)
            {
                var min = values.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
                var max = values.Aggregate(new Vector3(float.MinValue), Vector3.Max);
                accessor["min"] = Array3(min);
                accessor["max"] = Array3(max);
            }

            return Add(accessor);
        }

        public int Vec2Accessor(Vector2[] values)
        {
            var data = new byte[values.Length * 8];
            for (var i = 0; i < values.Length; i++)
            {
                BitConverter.TryWriteBytes(data.AsSpan(i * 8), values[i].X);
                BitConverter.TryWriteBytes(data.AsSpan(i * 8 + 4), values[i].Y);
            }

            return Add(Accessor(View(data, 34962), 5126, values.Length, "VEC2"));
        }

        /// <summary>A float4 accessor; <paramref name="vertex"/> true for vertex attributes, whose views need the vertex buffer target.</summary>
        public int Vec4Accessor(Vector4[] values, bool vertex = false)
        {
            var data = new byte[values.Length * 16];
            for (var i = 0; i < values.Length; i++)
            {
                BitConverter.TryWriteBytes(data.AsSpan(i * 16), values[i].X);
                BitConverter.TryWriteBytes(data.AsSpan(i * 16 + 4), values[i].Y);
                BitConverter.TryWriteBytes(data.AsSpan(i * 16 + 8), values[i].Z);
                BitConverter.TryWriteBytes(data.AsSpan(i * 16 + 12), values[i].W);
            }

            return Add(Accessor(View(data, vertex ? 34962 : null), 5126, values.Length, "VEC4"));
        }

        public int ScalarAccessor(float[] values)
        {
            var data = new byte[values.Length * 4];
            for (var i = 0; i < values.Length; i++)
            {
                BitConverter.TryWriteBytes(data.AsSpan(i * 4), values[i]);
            }

            var accessor = Accessor(View(data, null), 5126, values.Length, "SCALAR");
            accessor["min"] = new JsonArray(values.Length > 0 ? values.Min() : 0f);
            accessor["max"] = new JsonArray(values.Length > 0 ? values.Max() : 0f);
            return Add(accessor);
        }

        public int MatrixAccessor(Matrix4x4[] values)
        {
            var data = new byte[values.Length * 64];
            for (var i = 0; i < values.Length; i++)
            {
                var m = values[i];
                // System.Numerics is row-vector; glTF stores column-major for column vectors, which is the same memory order.
                float[] cells = [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
                for (var c = 0; c < 16; c++)
                {
                    BitConverter.TryWriteBytes(data.AsSpan(i * 64 + c * 4), cells[c]);
                }
            }

            return Add(Accessor(View(data, null), 5126, values.Length, "MAT4"));
        }

        public int IndexAccessor(int[] indices, int vertexCount)
        {
            if (vertexCount <= ushort.MaxValue)
            {
                var data = new byte[indices.Length * 2 + (indices.Length % 2) * 2];
                for (var i = 0; i < indices.Length; i++)
                {
                    BitConverter.TryWriteBytes(data.AsSpan(i * 2), (ushort)indices[i]);
                }

                return Add(Accessor(View(data[..(indices.Length * 2)], 34963), 5123, indices.Length, "SCALAR"));
            }

            var wide = new byte[indices.Length * 4];
            for (var i = 0; i < indices.Length; i++)
            {
                BitConverter.TryWriteBytes(wide.AsSpan(i * 4), (uint)indices[i]);
            }

            return Add(Accessor(View(wide, 34963), 5125, indices.Length, "SCALAR"));
        }

        public int JointsAccessor(VertexSkin[] skin, int boneCount)
        {
            if (boneCount <= 256)
            {
                var data = new byte[skin.Length * 4];
                for (var i = 0; i < skin.Length; i++)
                {
                    data[i * 4] = (byte)Clamp(skin[i].Joint0, boneCount);
                    data[i * 4 + 1] = (byte)Clamp(skin[i].Joint1, boneCount);
                    data[i * 4 + 2] = (byte)Clamp(skin[i].Joint2, boneCount);
                    data[i * 4 + 3] = (byte)Clamp(skin[i].Joint3, boneCount);
                }

                return Add(Accessor(View(data, 34962), 5121, skin.Length, "VEC4"));
            }

            var wide = new byte[skin.Length * 8];
            for (var i = 0; i < skin.Length; i++)
            {
                BitConverter.TryWriteBytes(wide.AsSpan(i * 8), (ushort)Clamp(skin[i].Joint0, boneCount));
                BitConverter.TryWriteBytes(wide.AsSpan(i * 8 + 2), (ushort)Clamp(skin[i].Joint1, boneCount));
                BitConverter.TryWriteBytes(wide.AsSpan(i * 8 + 4), (ushort)Clamp(skin[i].Joint2, boneCount));
                BitConverter.TryWriteBytes(wide.AsSpan(i * 8 + 6), (ushort)Clamp(skin[i].Joint3, boneCount));
            }

            return Add(Accessor(View(wide, 34962), 5123, skin.Length, "VEC4"));
        }

        public int WeightsAccessor(VertexSkin[] skin)
        {
            var values = new Vector4[skin.Length];
            for (var i = 0; i < skin.Length; i++)
            {
                var w = new Vector4(skin[i].Weight0, skin[i].Weight1, skin[i].Weight2, skin[i].Weight3);
                var total = w.X + w.Y + w.Z + w.W;
                values[i] = total > 0f ? w / total : new Vector4(1, 0, 0, 0);
            }

            return Vec4Accessor(values, vertex: true);
        }

        public byte[] Finish(JsonObject root)
        {
            while (_bin.Length % 4 != 0)
            {
                _bin.WriteByte(0);
            }

            root["buffers"] = new JsonArray { new JsonObject { ["byteLength"] = _bin.Length } };
            root["bufferViews"] = _views;
            root["accessors"] = _accessors;
            var json = JsonSerializer.SerializeToUtf8Bytes(root);
            var jsonPadded = json.Length + (4 - json.Length % 4) % 4;
            var bin = _bin.ToArray();
            using var output = new MemoryStream();
            using var w = new BinaryWriter(output);
            w.Write(0x46546C67u);
            w.Write(2u);
            w.Write((uint)(12 + 8 + jsonPadded + 8 + bin.Length));
            w.Write((uint)jsonPadded);
            w.Write(0x4E4F534Au);
            w.Write(json);
            for (var i = json.Length; i < jsonPadded; i++)
            {
                w.Write((byte)0x20);
            }

            w.Write((uint)bin.Length);
            w.Write(0x004E4942u);
            w.Write(bin);
            w.Flush();
            return output.ToArray();
        }

        private static int Clamp(int joint, int count) => joint >= 0 && joint < count ? joint : 0;

        private static JsonObject Accessor(int view, int componentType, int count, string type) =>
            new() { ["bufferView"] = view, ["componentType"] = componentType, ["count"] = count, ["type"] = type };

        private int Add(JsonObject accessor)
        {
            _accessors.Add(accessor);
            return _accessors.Count - 1;
        }
    }
}
