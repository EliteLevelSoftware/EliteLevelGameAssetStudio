using System.Buffers.Binary;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>
/// PSPB, a static prop mesh (version 12). Fields this reader uses:
/// <list type="bullet">
/// <item>0x08 size; 0x30 bounds min (3 floats), 0x3C bounds max (3 floats)</item>
/// <item>0x58 offset of the embedded "pb" texture (every prop on the disc has one)</item>
/// <item>0x190 the VIF chain, up to the draw-group record at the offset stored at 0x140</item>
/// </list>
/// Textured batches carry UVs. Batches without UVs repeat the same surface for a
/// reflection pass, so they are kept only when a prop has no textured batch.
/// </summary>
internal static class PspbModel
{
    public const int VifStart = 0x190;

    public static bool IsProp(ReadOnlySpan<byte> data) => data.Length >= VifStart && data[..4].SequenceEqual("PSPB"u8);

    public static (ModelAsset Model, int? TextureOffset) Read(ReadOnlySpan<byte> data, string name)
    {
        if (!IsProp(data))
        {
            throw new InvalidDataException("Not a PSPB prop mesh.");
        }

        var min = new Vec3(F(data, 0x30), F(data, 0x34), F(data, 0x38));
        var max = new Vec3(F(data, 0x3C), F(data, 0x40), F(data, 0x44));
        var texture = FindTexture(data);
        var end = data.Length;
        var group = BinaryPrimitives.ReadInt32LittleEndian(data[0x140..]);
        if (group > VifStart && group < end)
        {
            end = group;
        }

        if (texture is { } t && t > VifStart && t < end)
        {
            end = t;
        }

        var decoded = new List<StripBatch>();
        var skipped = 0;
        foreach (var batch in VifMesh.ReadBatches(data, VifStart, end))
        {
            var strip = VifMesh.Decode(data, batch, min, max);
            if (strip is null)
            {
                skipped++;
                continue;
            }

            decoded.Add(strip);
        }

        var textured = decoded.Any(strip => strip.Uvs is not null);
        var builder = new MeshBuilder();
        var reflection = 0;
        foreach (var strip in decoded)
        {
            if (textured && strip.Uvs is null)
            {
                reflection++;
                continue;
            }

            builder.Add(strip, 0);
        }

        if (builder.Batches == 0)
        {
            throw new InvalidDataException("No VIF batch in this prop decoded.");
        }

        var (vertices, surfaces) = builder.Build(_ => "mesh");
        var material = new MaterialSlot(
            textured && texture is not null ? "diffuse" : "untextured",
            textured && texture is not null ? 0 : null,
            BlendMode.Opaque,
            1f,
            textured ? null : "This prop has no UVs; its texture is applied as a reflection.");
        var notes = new List<string> { "PS2", $"{builder.Batches} VIF batches", $"{builder.Triangles} triangles" };
        if (reflection > 0)
        {
            notes.Add($"{reflection} reflection-pass batches not drawn");
        }

        if (skipped > 0)
        {
            notes.Add($"{skipped} batches skipped");
        }

        return (new ModelAsset(name, vertices, surfaces, [material], null, null, string.Join(", ", notes)), texture);
    }

    /// <summary>The embedded texture: the offset at 0x58 when it holds one, else the first "pb" after the VIF chain.</summary>
    public static int? FindTexture(ReadOnlySpan<byte> data)
    {
        var stored = BinaryPrimitives.ReadInt32LittleEndian(data[0x58..]);
        if (stored > 0 && stored + PbTexture.HeaderSize <= data.Length && PbTexture.IsTexture(data[stored..]))
        {
            return stored;
        }

        for (var offset = VifStart; offset + PbTexture.HeaderSize <= data.Length; offset += 16)
        {
            if (PbTexture.IsTexture(data[offset..]))
            {
                return offset;
            }
        }

        return null;
    }

    private static float F(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
}
