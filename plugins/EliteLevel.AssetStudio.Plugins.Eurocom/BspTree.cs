using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

public static class BspTree
{
    public readonly record struct Node(Vec4 Plane, short Left, short Right);

    internal static (Node[] Nodes, int ZoneLeaves) Read(Bin bin, int address)
    {
        var nodes = new List<Node>();
        var maxNode = 0;
        var current = 0;
        while (true)
        {
            var at = address + nodes.Count * 32;
            var left = bin.I16(at + 16);
            var right = bin.I16(at + 18);
            if (left > 0)
            {
                maxNode = Math.Max(maxNode, left);
            }

            if (right > 0)
            {
                maxNode = Math.Max(maxNode, right);
            }

            nodes.Add(new Node(new Vec4(bin.F32(at), bin.F32(at + 4), bin.F32(at + 8), bin.F32(at + 12)), left, right));
            current++;
            if (current > maxNode || current >= 0x8000)
            {
                break;
            }
        }

        var leaves = 0;
        foreach (var node in nodes)
        {
            if (node.Left <= 0)
            {
                leaves++;
            }

            if (node.Right <= 0)
            {
                leaves++;
            }
        }

        return (nodes.ToArray(), leaves);
    }
}
