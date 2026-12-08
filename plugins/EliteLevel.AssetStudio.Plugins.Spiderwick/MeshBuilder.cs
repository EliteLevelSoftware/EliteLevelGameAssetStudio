using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>Collects strip batches into one indexed mesh with a surface per material.</summary>
internal sealed class MeshBuilder
{
    private readonly List<MeshVertex> _vertices = [];
    private readonly Dictionary<int, List<int>> _indices = [];

    public int Batches { get; private set; }

    public int Triangles { get; private set; }

    public int VertexCount => _vertices.Count;

    public void Add(StripBatch batch, int material)
    {
        var first = _vertices.Count;
        var n = batch.Positions.Length;
        var normals = batch.Normals ?? FaceNormals(batch);
        for (var i = 0; i < n; i++)
        {
            var uv = batch.Uvs?[i] ?? new Vec2(0, 0);
            var colour = batch.Colors?[i] ?? new Vec4(1, 1, 1, 1);
            _vertices.Add(new MeshVertex(batch.Positions[i], Normalize(normals[i]), uv, colour));
        }

        if (!_indices.TryGetValue(material, out var list))
        {
            list = [];
            _indices[material] = list;
        }

        foreach (var (a, b, c) in VifMesh.StripTriangles(batch.Kick))
        {
            if (Degenerate(batch.Positions[a], batch.Positions[b], batch.Positions[c]))
            {
                continue;
            }

            list.Add(first + a);
            list.Add(first + b);
            list.Add(first + c);
            Triangles++;
        }

        Batches++;
    }

    public (MeshVertex[] Vertices, MeshSurface[] Surfaces) Build(Func<int, string> surfaceName) =>
        (_vertices.ToArray(),
         _indices.Where(pair => pair.Value.Count > 0)
             .OrderBy(pair => pair.Key)
             .Select(pair => new MeshSurface(surfaceName(pair.Key), pair.Value.ToArray(), pair.Key, false))
             .ToArray());

    private static Vec3[] FaceNormals(StripBatch batch)
    {
        var sums = new Vec3[batch.Positions.Length];
        foreach (var (a, b, c) in VifMesh.StripTriangles(batch.Kick))
        {
            var pa = batch.Positions[a];
            var pb = batch.Positions[b];
            var pc = batch.Positions[c];
            var ux = pb.X - pa.X;
            var uy = pb.Y - pa.Y;
            var uz = pb.Z - pa.Z;
            var vx = pc.X - pa.X;
            var vy = pc.Y - pa.Y;
            var vz = pc.Z - pa.Z;
            var n = new Vec3((uy * vz) - (uz * vy), (uz * vx) - (ux * vz), (ux * vy) - (uy * vx));
            foreach (var index in (int[])[a, b, c])
            {
                var s = sums[index];
                sums[index] = new Vec3(s.X + n.X, s.Y + n.Y, s.Z + n.Z);
            }
        }

        return sums;
    }

    private static Vec3 Normalize(Vec3 v)
    {
        var length = MathF.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
        return length < 1e-12f ? new Vec3(0, 1, 0) : new Vec3(v.X / length, v.Y / length, v.Z / length);
    }

    private static bool Degenerate(Vec3 a, Vec3 b, Vec3 c) => a == b || b == c || a == c;
}
