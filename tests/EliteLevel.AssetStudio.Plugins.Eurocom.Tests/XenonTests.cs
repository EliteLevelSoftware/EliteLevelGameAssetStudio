using System.Buffers.Binary;
using EliteLevel.AssetStudio.Geometry;

namespace EliteLevel.AssetStudio.Plugins.Eurocom.Tests;

public class XenonTests
{
    [Fact]
    public void Edl_decodes_literals_matches_and_the_end_marker()
    {
        var bits = new Bits();
        foreach (var c in "ab")
        {
            bits.Literal((byte)c);
        }

        // Match: 1, short form 1, no prefix 0, distance - 1 = 1, length 2.
        bits.Put(1, 1).Put(1, 1).Put(0, 1).Put(1, 8);
        bits.Literal((byte)'c');
        bits.Put(1, 1).Put(1, 1).Put(1, 1).Put(1, 1).Put(0, 8);
        var block = bits.Block(5);
        Assert.Equal("ababc", System.Text.Encoding.ASCII.GetString(Edl.Decode(block)));
    }

    [Fact]
    public void Edl_rejects_a_stream_that_overruns_its_size()
    {
        var bits = new Bits();
        bits.Literal(1).Literal(2).Literal(3);
        bits.Put(1, 1).Put(1, 1).Put(1, 1).Put(1, 1).Put(0, 8);
        Assert.Throws<InvalidDataException>(() => Edl.Decode(bits.Block(2)));
    }

    [Fact]
    public void Resource_table_lists_and_loads_stored_and_compressed_resources()
    {
        var bits = new Bits();
        bits.Literal(0xAF).Literal(0).Literal(0).Literal(0x08);
        bits.Put(1, 1).Put(1, 1).Put(1, 1).Put(1, 1).Put(0, 8);
        var edb = XenonFile([(0x48, 0x42000000, 0xC2000001, bits.Block(4)), (0x50, 0x43000000, 0xC3000002, [1, 2, 3, 4])], storedSecond: true);
        var table = XenonEdb.ReadTable(edb);
        Assert.Equal(2, table.Count);
        Assert.Equal(XenonEdb.TextureKind, table[0].Kind);
        Assert.Equal(new byte[] { 0xAF, 0, 0, 0x08 }, XenonEdb.Load(edb, table[0]));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, XenonEdb.Load(edb, table[1]));
    }

    [Fact]
    public void Tiled_dxt1_texture_matches_the_linear_decode()
    {
        const int width = 16, height = 8;
        int wide = width / 4, high = height / 4;
        var linear = new byte[wide * high * 8];
        for (var i = 0; i < wide * high; i++)
        {
            // Solid colour blocks with distinct 565 endpoints.
            BinaryPrimitives.WriteUInt16LittleEndian(linear.AsSpan(i * 8), (ushort)(0x1000 * (i + 1)));
            BinaryPrimitives.WriteUInt16LittleEndian(linear.AsSpan((i * 8) + 2), 0);
        }

        var resource = new byte[0x1000 + (32 * 32 * 8)];
        resource[3] = 0x08;
        BinaryPrimitives.WriteUInt16BigEndian(resource.AsSpan(0x24), width);
        BinaryPrimitives.WriteUInt16BigEndian(resource.AsSpan(0x26), height);
        resource[0x2F] = XenonTexture.Dxt1;
        BinaryPrimitives.WriteUInt32BigEndian(resource.AsSpan(0x7C), 0x1000 - 0x7C);
        for (var y = 0; y < high; y++)
        {
            for (var x = 0; x < wide; x++)
            {
                var to = 0x1000 + (TextureSwizzle.Xbox360(x, y, wide, 8) * 8);
                var from = ((y * wide) + x) * 8;
                for (var b = 0; b < 8; b += 2)
                {
                    resource[to + b] = linear[from + b + 1];
                    resource[to + b + 1] = linear[from + b];
                }
            }
        }

        var texture = XenonTexture.Read(resource, "t");
        Assert.True(texture.Decoded);
        Assert.Equal("DXT1", texture.Format);
        Assert.True(PcPixels.TryDecode(linear, width, height, PcPixels.Dxt1, out var expected));
        Assert.Equal(expected, texture.Rgba);
    }

    [Fact]
    public void Dxn_rebuilds_the_normal_z_channel()
    {
        var block = new byte[16];
        block[0] = 255;
        block[1] = 255;
        block[8] = 128;
        block[9] = 128;
        var rgba = XenonTexture.DecodeDxn(block, 4, 4);
        Assert.Equal(255, rgba[0]);
        Assert.Equal(128, rgba[1]);
        Assert.Equal(128, rgba[2]);
    }

    [Fact]
    public void Entity_reads_submeshes_indices_positions_and_uvs()
    {
        var resource = Entity();
        var mesh = XenonEntity.Read(resource);
        Assert.Equal(4, mesh.Positions.Length);
        Assert.Equal(new[] { 0, 1, 2, 2, 1, 3 }, mesh.Indices);
        Assert.Single(mesh.Submeshes);
        Assert.Equal(0xC3000002u, mesh.Submeshes[0].Material);
        Assert.Equal(new PluginApi.Vec3(1, 0, 1), mesh.Positions[3]);
        Assert.Equal(1f, mesh.Uvs[3].X);
        Assert.Null(mesh.Note);
    }

    [Fact]
    public async Task Source_lists_xenon_resources_and_decodes_on_demand()
    {
        var edb = XenonFile([(0x50, 0x43000000, 0xC3000002, Material()), (0x58, 0x44000000, 0xC4000003, Entity())], storedSecond: true, storeAll: true);
        var root = Path.Combine(Path.GetTempPath(), "egas-xenon-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "test_geo.edb"), edb);
            await using var mount = await Core.MountedSource.OpenAsync(root, CancellationToken.None);
            await using var source = (EurocomSource)await new EurocomPlugin().OpenAsync(mount.Files, CancellationToken.None);
            await AssertListsAndDecodes(source);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task AssertListsAndDecodes(EurocomSource source)
    {
        var entries = new List<PluginApi.AssetEntry>();
        await foreach (var entry in source.EnumerateAsync(CancellationToken.None))
        {
            entries.Add(entry);
        }

        var model = Assert.Single(entries, entry => entry.Kind == PluginApi.AssetKind.Model);
        Assert.Contains("x360", model.Tags);
        var asset = await source.ReadModelAsync(model, CancellationToken.None);
        Assert.Equal(4, asset.Vertices.Length);
        Assert.Contains(entries, entry => entry.Kind == PluginApi.AssetKind.Raw && entry.Tags.Contains("material"));
    }

    internal static byte[] Material()
    {
        var bytes = new byte[0x40];
        bytes[0] = 0xAF;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x20), 0x10);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x34), 0xC2000001);
        return bytes;
    }

    private static byte[] Entity()
    {
        var bytes = new byte[0x300];
        bytes[0] = 0xAF;
        bytes[3] = 0x09;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x80), 4);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x84), 6);
        foreach (var (at, value) in new[] { (0xA0, 0f), (0xA4, 0f), (0xA8, 0f), (0xB0, 1f), (0xB4, 0f), (0xB8, 1f) })
        {
            BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(at), value);
        }

        // Submesh: flags, 2 triangles, part base 0, first vertex 0, 4 vertices, first index 0, material.
        var record = new uint[] { 0x00030000, 2, 0, 0, 4, 0, 0xC3000002, 0 };
        for (var i = 0; i < record.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0xD4 + (i * 4)), record[i]);
        }

        ushort[] indices = [0, 1, 2, 2, 1, 3];
        for (var i = 0; i < indices.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x180 + (i * 2)), indices[i]);
        }

        // Relocation table at 0x190 with no entries; GPU data at 0x1A0.
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0x20), 0x190 - 0x20);
        float[][] points = [[0, 0, 0], [1, 0, 0], [0, 0, 1], [1, 0, 1]];
        for (var i = 0; i < 4; i++)
        {
            for (var a = 0; a < 3; a++)
            {
                BinaryPrimitives.WriteSingleBigEndian(bytes.AsSpan(0x1A0 + (i * 12) + (a * 4)), points[i][a]);
            }
        }

        var end = 0x1A0 + 48 + 64;
        var result = bytes.AsSpan(0, end).ToArray();
        for (var i = 0; i < 4; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(end - 16 + (i * 4)), BitConverter.HalfToUInt16Bits((Half)points[i][0]));
            BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(end - 16 + (i * 4) + 2), BitConverter.HalfToUInt16Bits((Half)points[i][2]));
        }

        return result;
    }

    internal static byte[] XenonFile((int List, uint Tag, uint Hash, byte[] Data)[] items, bool storedSecond, bool storeAll = false)
    {
        var header = new byte[Math.Max(0x100, 0xA0 + (items.Length * 28))];
        "GEOM"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), XenonEdb.Version);
        var body = new List<byte>(header);
        var tableAt = 0xA0;
        var dataAt = tableAt + (items.Length * 28);
        var data = new List<byte>();
        for (var i = 0; i < items.Length; i++)
        {
            var (list, tag, hash, payload) = items[i];
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(list), 1);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(list + 4), tableAt + (i * 28) - (list + 4));
            var record = new byte[28];
            BinaryPrimitives.WriteUInt32BigEndian(record, tag);
            BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(4), hash);
            BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(16), dataAt + data.Count);
            BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(20), payload.Length);
            BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(24), (storeAll || (storedSecond && i == 1)) ? 0 : 4);
            record.CopyTo(header, tableAt + (i * 28));
            data.AddRange(payload);
        }

        var file = header.AsSpan(0, dataAt).ToArray().Concat(data).ToArray();
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(0x14), file.Length);
        return file;
    }

    /// <summary>Writes an EDL type 2 bit stream: values LSB first into big-endian 32-bit words.</summary>
    private sealed class Bits
    {
        private readonly List<byte> _bytes = [];
        private ulong _buffer;
        private int _count;

        public Bits Put(uint value, int count)
        {
            _buffer |= (ulong)value << _count;
            _count += count;
            while (_count >= 32)
            {
                Flush();
            }

            return this;
        }

        public Bits Literal(byte value) => Put(0, 1).Put(value, 8);

        public byte[] Block(int decodedSize)
        {
            while (_count > 0)
            {
                Flush();
            }

            var block = new byte[12 + _bytes.Count];
            "EDL"u8.CopyTo(block);
            block[3] = 0x82;
            BinaryPrimitives.WriteInt32BigEndian(block.AsSpan(4), block.Length);
            BinaryPrimitives.WriteInt32BigEndian(block.AsSpan(8), decodedSize);
            _bytes.CopyTo(block, 12);
            return block;
        }

        private void Flush()
        {
            var word = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(word, (uint)_buffer);
            _bytes.AddRange(word);
            _buffer >>= 32;
            _count = Math.Max(0, _count - 32);
        }
    }
}
