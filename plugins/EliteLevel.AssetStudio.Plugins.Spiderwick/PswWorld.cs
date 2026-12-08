using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>
/// PSWB, the level file inside a .PSW (after the ZLIB wrapper). It holds the level's
/// VIF geometry and some "pb" textures on 16-byte boundaries. Which texture each batch
/// uses is not mapped yet, so levels draw with their baked vertex colours.
/// </summary>
internal static class PswWorld
{
    private static ReadOnlySpan<byte> GifUnpack => [0x00, 0xC0, 0x01, 0x6C];

    public static bool IsWorld(ReadOnlySpan<byte> data) => data.Length >= 0x100 && data[..4].SequenceEqual("PSWB"u8);

    /// <summary>Offsets of the embedded textures.</summary>
    public static List<int> FindTextures(ReadOnlySpan<byte> data)
    {
        var found = new List<int>();
        for (var offset = 0; offset + PbTexture.HeaderSize <= data.Length; offset += 16)
        {
            if (!PbTexture.IsTexture(data[offset..]))
            {
                continue;
            }

            try
            {
                var (width, height, _, size) = PbTexture.ReadHeader(data[offset..]);
                if (width is > 0 and <= 4096 && height is > 0 and <= 4096 && size > 0 && offset + PbTexture.HeaderSize + size <= data.Length)
                {
                    found.Add(offset);
                    offset += ((PbTexture.HeaderSize + size) & ~15) - 16;
                }
            }
            catch (InvalidDataException)
            {
            }
        }

        return found;
    }

    public static ModelAsset ReadLevel(ReadOnlySpan<byte> data, string name)
    {
        if (!IsWorld(data))
        {
            throw new InvalidDataException("Not a PSWB level.");
        }

        var builder = new MeshBuilder();
        var skipped = 0;
        var offset = 0;
        var zero = new Vec3(0, 0, 0);
        while (true)
        {
            var hit = data[offset..].IndexOf(GifUnpack);
            if (hit < 0)
            {
                break;
            }

            var start = offset + hit;
            var batches = VifMesh.ReadBatches(data, start, data.Length, out var stop);
            foreach (var batch in batches)
            {
                var strip = VifMesh.Decode(data, batch, zero, zero);
                if (strip is null || batch.Unpacks.Any(unpack => unpack.Components == 3 && unpack.ComponentBytes == 2))
                {
                    skipped++;
                    continue;
                }

                builder.Add(strip, 0);
            }

            offset = Math.Max(stop, start + 4);
        }

        if (builder.Batches == 0)
        {
            throw new InvalidDataException("No level geometry decoded.");
        }

        var (vertices, surfaces) = builder.Build(_ => "level");
        var material = new MaterialSlot("vertex colour", null, BlendMode.Opaque, 1f, "Level textures are listed separately; which batch uses which is not mapped yet.");
        var note = $"PS2 level, {builder.Batches} VIF batches, {builder.Triangles} triangles" + (skipped > 0 ? $", {skipped} batches skipped" : "");
        return new ModelAsset(name, vertices, surfaces, [material], null, null, note);
    }
}
