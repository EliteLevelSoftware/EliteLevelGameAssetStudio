using System.Buffers.Binary;
using System.Text;

namespace EliteLevel.AssetStudio.Plugins.Eurocom.Tests;

internal sealed class Buf
{
    public byte[] Bytes = new byte[16];

    public void Ensure(int size)
    {
        if (Bytes.Length < size)
        {
            Array.Resize(ref Bytes, size);
        }
    }

    public void Put(int offset, ReadOnlySpan<byte> data)
    {
        Ensure(offset + data.Length);
        data.CopyTo(Bytes.AsSpan(offset));
    }

    public void U8(int offset, byte value)
    {
        Ensure(offset + 1);
        Bytes[offset] = value;
    }

    public void U16(int offset, int value)
    {
        Ensure(offset + 2);
        BinaryPrimitives.WriteUInt16LittleEndian(Bytes.AsSpan(offset), (ushort)value);
    }

    public void U32(int offset, uint value)
    {
        Ensure(offset + 4);
        BinaryPrimitives.WriteUInt32LittleEndian(Bytes.AsSpan(offset), value);
    }

    public void I32(int offset, int value) => U32(offset, unchecked((uint)value));

    public void F32(int offset, float value)
    {
        Ensure(offset + 4);
        BinaryPrimitives.WriteSingleLittleEndian(Bytes.AsSpan(offset), value);
    }

    public byte[] ToArray() => Bytes.ToArray();
}

public static class Fixtures
{
    public static byte[] FileListBin()
    {
        var files = new (byte[] Path, byte[] Payload, uint Hash, uint Version)[]
        {
            (Encoding.ASCII.GetBytes("x:\\fixture\\binary\\_bin_pc\\one.edb\0"), Encoding.ASCII.GetBytes("EDB-PAYLOAD-ONEEDB-PAYLOAD-ONEEDB-PAYLOAD-ONE"), 0x01000001, 252),
            (Encoding.ASCII.GetBytes("x:\\fixture\\sound\\two.sfx\0"), Enumerable.Range(0, 64).Select(i => (byte)i).ToArray(), 0x01000002, 10),
            (Encoding.ASCII.GetBytes("x:\\fixture\\albert\\hashcodes.h\0"), "#define HT_File_Fixture 0x01000003\n"u8.ToArray(), 0x01000003, 0)
        };
        var data = new MemoryStream();
        var addresses = new List<uint>();
        foreach (var file in files)
        {
            addresses.Add((uint)data.Length);
            data.Write(file.Payload);
            var pad = (int)((-data.Length) & 0x7FF);
            data.Write(new byte[pad]);
        }

        var info = new MemoryStream();
        for (var i = 0; i < files.Length; i++)
        {
            var file = files[i];
            WriteU32(info, (uint)file.Payload.Length);
            WriteU32(info, file.Hash);
            WriteU32(info, file.Version);
            WriteU32(info, 0);
            WriteU32(info, 1);
            WriteU32(info, addresses[i]);
            WriteU32(info, 0);
        }

        var strings = new byte[files.Length][];
        for (var i = 0; i < files.Length; i++)
        {
            var copy = files[i].Path.ToArray();
            Names.ScrambleV7(copy, i);
            strings[i] = copy;
        }

        const int header = 0x14;
        var nameTable = header + (int)info.Length;
        var offsets = new int[files.Length];
        var cursor = nameTable + 4 * files.Length;
        for (var i = 0; i < files.Length; i++)
        {
            offsets[i] = cursor - (nameTable + 4 * i);
            cursor += strings[i].Length;
        }

        var bin = new MemoryStream();
        WriteU32(bin, 7);
        WriteU32(bin, (uint)cursor);
        WriteI32(bin, files.Length);
        bin.Write(new byte[2]);
        bin.Write(new byte[2]);
        WriteU32(bin, (uint)(nameTable - 0x10));
        info.Position = 0;
        info.CopyTo(bin);
        foreach (var offset in offsets)
        {
            WriteU32(bin, unchecked((uint)offset));
        }

        foreach (var text in strings)
        {
            bin.Write(text);
        }

        return bin.ToArray();
    }

    public static byte[] FileListData()
    {
        var payloads = new byte[][]
        {
            Encoding.ASCII.GetBytes("EDB-PAYLOAD-ONEEDB-PAYLOAD-ONEEDB-PAYLOAD-ONE"),
            Enumerable.Range(0, 64).Select(i => (byte)i).ToArray(),
            "#define HT_File_Fixture 0x01000003\n"u8.ToArray()
        };
        var data = new MemoryStream();
        foreach (var payload in payloads)
        {
            data.Write(payload);
            data.Write(new byte[(int)((-data.Length) & 0x7FF)]);
        }

        return data.ToArray();
    }

    public static byte[] AnimEdb()
    {
        var buf = new Buf();
        Header(buf, 0x01000010);
        var anims = new[]
        {
            Anim0(),
            Anim1()
        };
        const int list = 0x100;
        HashArray(buf, 0x58, anims.Length, list);
        var cursor = 0x200;
        for (var i = 0; i < anims.Length; i++)
        {
            var anim = anims[i];
            var headerAt = cursor;
            buf.Ensure(headerAt + 0xA0);
            cursor = headerAt + 0xA0;
            buf.U32(headerAt, 0x102);
            buf.U32(headerAt + 4, anim.Hash);
            buf.U16(headerAt + 0x0C, 0x111E);
            buf.U16(headerAt + 0x0E, anim.Frames);
            buf.U8(headerAt + 0x14, (byte)anim.Bones);
            buf.U32(headerAt + 0x20, 0xFFFFFFFF);
            buf.U32(headerAt + 0x24, anim.Skin);
            var mask = new byte[16];
            mask[0] = (byte)anim.TranslationMask;
            buf.Put(headerAt + 0x60, mask);
            buf.F32(headerAt + 0x8C, anim.Root.X);
            buf.F32(headerAt + 0x90, anim.Root.Y);
            buf.F32(headerAt + 0x94, anim.Root.Z);
            var blobs = new byte[anim.Chunks.Length][];
            for (var chunk = 0; chunk < anim.Chunks.Length; chunk++)
            {
                var item = anim.Chunks[chunk];
                var span = item.End - item.Start + 1 + (chunk < anim.Chunks.Length - 1 ? 1 : 0);
                blobs[chunk] = EncodeChunk(anim.Bones, item.Channels, item.Start, span);
            }

            int stride;
            if (anim.Chunks.Length > 1)
            {
                stride = (blobs.Max(blob => blob.Length) + 31) & ~31;
                var table = cursor;
                var chunkTable = table + 4;
                buf.Ensure(chunkTable + 4 + 2 * anim.Chunks.Length + 4);
                buf.I32(headerAt + 0x38, ((table - (headerAt + 0x38)) << 8) | (1 << 5));
                buf.I32(table, (chunkTable - table) << 8);
                buf.U16(chunkTable, stride & 0xFFFF);
                buf.U16(chunkTable + 2, stride >> 16);
                for (var chunk = 0; chunk < anim.Chunks.Length; chunk++)
                {
                    buf.U16(chunkTable + 4 + 2 * chunk, anim.Chunks[chunk].End);
                }

                cursor = (chunkTable + 4 + 2 * anim.Chunks.Length + 31) & ~31;
            }
            else
            {
                stride = (blobs[0].Length + 31) & ~31;
            }

            var motion = (cursor + 31) & ~31;
            buf.Ensure(motion + stride * blobs.Length);
            for (var chunk = 0; chunk < blobs.Length; chunk++)
            {
                buf.Put(motion + chunk * stride, blobs[chunk]);
            }

            var size = stride * blobs.Length;
            cursor = motion + size;
            var entry = list + 32 * i;
            buf.U32(entry, anim.Hash);
            buf.U16(entry + 4, 0);
            buf.U16(entry + 6, 0);
            buf.U32(entry + 8, (uint)headerAt);
            buf.U32(entry + 12, 0);
            buf.U32(entry + 16, (uint)motion);
            buf.U32(entry + 20, 0);
            buf.U32(entry + 24, (uint)size);
            buf.U32(entry + 28, anim.Skin);
        }

        return buf.ToArray();
    }

    public static byte[] SkinEdb()
    {
        var buf = new Buf();
        Header(buf, 0x01000011);
        const int entities = 0x100;
        const int skins = 0x140;
        HashArray(buf, 0x50, 1, entities);
        HashArray(buf, 0x60, 1, skins);
        const int mesh = 0x200;
        const int vertices = 0x2C0;
        var points = new[] { (0f, 0f, 0f), (1f, 0f, 0f), (0f, 2f, 0f) };
        buf.U32(mesh, 0x601);
        buf.U32(mesh + 0x78, (uint)points.Length);
        buf.I32(mesh + 0x5C, vertices - (mesh + 0x5C));
        for (var i = 0; i < points.Length; i++)
        {
            var point = points[i];
            buf.F32(vertices + 32 * i, point.Item1);
            buf.F32(vertices + 32 * i + 4, point.Item2);
            buf.F32(vertices + 32 * i + 8, point.Item3);
            buf.F32(vertices + 32 * i + 12, 0);
            buf.F32(vertices + 32 * i + 16, 0);
            buf.F32(vertices + 32 * i + 20, 1);
        }

        buf.U32(entities, 0x82000000);
        buf.U32(entities + 8, mesh);
        const int skin = 0x340;
        buf.Ensure(0x500);
        var world = new[] { (0f, 0f, 0f), (0f, 1f, 0f), (0f, 2f, 0f) };
        var parents = new ushort[] { 0xFFFF, 0, 1 };
        const int positions = 0x3C0;
        const int locals = 0x3F0;
        const int hierarchy = 0x420;
        buf.U32(skin + 4, 3);
        buf.I32(skin + 0x40, positions - (skin + 0x40));
        buf.I32(skin + 0x44, locals - (skin + 0x44));
        buf.I32(skin + 0x48, hierarchy - (skin + 0x48));
        for (var bone = 0; bone < 3; bone++)
        {
            buf.F32(positions + 16 * bone, world[bone].Item1);
            buf.F32(positions + 16 * bone + 4, world[bone].Item2);
            buf.F32(positions + 16 * bone + 8, world[bone].Item3);
            buf.F32(positions + 16 * bone + 12, 1);
            buf.U16(hierarchy + 8 * bone, parents[bone]);
            buf.U16(hierarchy + 8 * bone + 2, 2);
            var parent = parents[bone] == 0xFFFF ? (0f, 0f, 0f) : world[parents[bone]];
            buf.F32(locals + 16 * bone, world[bone].Item1 - parent.Item1);
            buf.F32(locals + 16 * bone + 4, world[bone].Item2 - parent.Item2);
            buf.F32(locals + 16 * bone + 8, world[bone].Item3 - parent.Item3);
            buf.F32(locals + 16 * bone + 12, 1);
        }

        const int record = 0x440;
        const int skinData = 0x460;
        const int part = 0x470;
        const int palette = 0x480;
        const int weights = 0x490;
        buf.I32(skin + 0x68, 1);
        buf.I32(skin + 0x6C, record - (skin + 0x6C));
        buf.I32(record, skinData - record);
        buf.U32(record + 4, 1);
        buf.U32(record + 8, 0);
        buf.U32(record + 12, 0);
        buf.I32(record + 16, -1);
        buf.I32(skinData, part - skinData);
        buf.U32(part, 3);
        buf.I32(part + 4, palette - (part + 4));
        buf.I32(part + 8, weights - (part + 8));
        buf.Put(palette, [2, 0, 1]);
        WriteWeight(buf, weights, [3, 0, 0, 0], [1f, 0, 0, 0]);
        WriteWeight(buf, weights + 20, [3, 6, 0, 0], [0.75f, 0.25f, 0, 0]);
        WriteWeight(buf, weights + 40, [0, 0, 0, 0], [1f, 0, 0, 0]);
        buf.U32(skins, 0x0D000099);
        buf.U32(skins + 8, skin);
        return buf.ToArray();
    }

    public static byte[] StripEdb()
    {
        var buf = new Buf();
        Header(buf, 0x01000020);
        const int entities = 0x100;
        HashArray(buf, 0x50, 1, entities);
        const int mesh = 0x180;
        const int textures = 0x220;
        const int strips = 0x240;
        const int vertices = 0x280;
        const int colors = 0x320;
        const int indices = 0x340;
        buf.U32(mesh, 0x601);
        buf.U32(mesh + 4, 1);
        buf.U32(mesh + 0x74, 2);
        buf.U32(mesh + 0x78, 4);
        buf.U32(mesh + 0x80, 9);
        buf.I32(mesh + 0x54, textures - (mesh + 0x54));
        buf.I32(mesh + 0x58, strips - (mesh + 0x58));
        buf.I32(mesh + 0x5C, vertices - (mesh + 0x5C));
        buf.I32(mesh + 0x60, colors - (mesh + 0x60));
        buf.I32(mesh + 0x6C, indices - (mesh + 0x6C));
        buf.U16(textures, 1);
        buf.U16(textures + 2, 3);
        buf.U32(strips, 1);
        buf.I32(strips + 4, 0);
        buf.U16(strips + 12, 0);
        buf.U32(strips + 16, 2);
        buf.I32(strips + 20, 0);
        buf.U16(strips + 28, 0x10);
        for (var i = 0; i < 4; i++)
        {
            buf.F32(vertices + 32 * i, i);
            buf.F32(vertices + 32 * i + 20, 1);
        }

        buf.Put(colors, [0x00, 0x00, 0x80, 0xFF, 0x80, 0x80, 0x80, 0x80, 0x10, 0x20, 0x30, 0x40, 0xFF, 0x00, 0x00, 0xFF]);
        for (var i = 0; i < 9; i++)
        {
            buf.U16(indices + 2 * i, i % 4);
        }

        buf.U32(entities, 0x82000001);
        buf.U32(entities + 8, mesh);
        return buf.ToArray();
    }

    public static byte[] TextureEdb()
    {
        var buf = new Buf();
        Header(buf, 0x01000030);
        const int list = 0x100;
        HashArray(buf, 0xB8, 1, list);
        const int texture = 0x140;
        const int pixels = 0x180;
        buf.U16(texture, 2);
        buf.U16(texture + 2, 2);
        buf.U16(texture + 4, 1);
        buf.U8(texture + 0x0C, 1);
        buf.U8(texture + 0x0D, 1);
        buf.U8(texture + 0x13, PcPixels.Argb8);
        buf.I32(texture + 0x1C, -1);
        var frame = texture + 0x1C + 4 + 8;
        buf.I32(frame, pixels - frame);
        buf.Put(pixels, [0x00, 0x00, 0xFF, 0xFF, 0x00, 0xFF, 0x00, 0xFF, 0xFF, 0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0x80]);
        buf.U32(list, 0x86000001);
        buf.U32(list + 8, texture);
        return buf.ToArray();
    }

    public static byte[] NavAndInstanceEdb()
    {
        var buf = new Buf();
        Header(buf, 0x01000040);
        const int list = 0x100;
        HashArray(buf, 0x50, 2, list);
        const int nav = 0x160;
        const int navVertices = 0x220;
        const int navTriangles = 0x260;
        buf.U32(nav, 0x607);
        buf.U32(nav + 0x6C, 4);
        buf.U32(nav + 0x70, 2);
        buf.U32(nav + 0x74, 1);
        buf.I32(nav + 0x78, navVertices - (nav + 0x78));
        buf.I32(nav + 0x7C, navTriangles - (nav + 0x7C));
        for (var i = 0; i < 4; i++)
        {
            buf.F32(navVertices + 12 * i, i);
            buf.F32(navVertices + 12 * i + 8, 1);
        }

        buf.U32(navTriangles, 0);
        buf.U32(navTriangles + 4, 1);
        buf.U32(navTriangles + 8, 2);
        buf.U32(navTriangles + 16, 0);
        buf.U32(navTriangles + 20, 2);
        buf.U32(navTriangles + 24, 3);
        const int instance = 0x300;
        buf.U32(instance, 0x606);
        buf.U32(instance + 0x54, 1);
        buf.U32(instance + 0x58, 4);
        buf.U16(instance + 0x5E, 1);
        buf.Ensure(0x400);
        buf.F32(instance + 0x60, 1);
        buf.F32(instance + 0x60 + 8, 2);
        buf.F32(instance + 0x60 + 36, 3);
        buf.U32(list, 0x02000010);
        buf.U32(list + 8, nav);
        buf.U32(list + 20, 0x82000006);
        buf.U32(list + 28, instance);
        return buf.ToArray();
    }

    public static byte[] MapEdb()
    {
        var buf = new Buf();
        Header(buf, 0x01000050);
        const int list = 0x100;
        HashArray(buf, 0x70, 1, list);
        const int map = 0x140;
        const int bsp = 0x200;
        buf.U32(map, 0x500);
        buf.I32(map + 4, bsp - (map + 4));
        buf.F32(bsp + 16, 0);
        buf.U16(bsp + 16, 1);
        buf.I32(bsp + 18, unchecked((int)(ushort)(-50) | (0 << 16)));
        buf.U16(bsp + 16, 1);
        buf.U16(bsp + 18, unchecked((ushort)(-50)));
        buf.U16(bsp + 32 + 16, 0);
        buf.U16(bsp + 32 + 18, 0);
        buf.U32(list, 0x05000001);
        buf.U32(list + 8, map);
        return buf.ToArray();
    }

    public static byte[] Bank()
    {
        static byte[] Chunk(string tag, byte[] payload)
        {
            var pad = (4 - (payload.Length & 3)) & 3;
            var bytes = new byte[8 + payload.Length + pad];
            Encoding.ASCII.GetBytes(tag).CopyTo(bytes, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)payload.Length);
            payload.CopyTo(bytes, 8);
            return bytes;
        }

        static byte[] Form(string kind, byte[] body)
        {
            var inner = new byte[4 + body.Length];
            Encoding.ASCII.GetBytes(kind).CopyTo(inner, 0);
            body.CopyTo(inner, 4);
            return Chunk("FORM", inner);
        }

        var wave0 = Enumerable.Range(0, 512).Select(i => (byte)(i & 0xFF)).ToArray();
        var wave1 = Enumerable.Range(0, 300).Select(i => (byte)(255 - (i & 0xFF))).ToArray();
        var audio = wave0.Concat(wave1).ToArray();
        byte[] Wave(uint hash, uint samples, uint offset, uint size)
        {
            var record = new byte[32];
            var values = new[] { hash, 22050u, samples, 1u, offset, size, 0u, 0u };
            for (var i = 0; i < values.Length; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(i * 4), values[i]);
            }

            return Chunk("WAV_", record);
        }

        var kids = new List<byte>();
        void Add(byte[] chunk) => kids.AddRange(chunk);
        Add(Chunk("INFO", Pack(2u, 1u)));
        Add(Form("PARA", Chunk("NAME", "SFX_FIXTURE_ONE\0"u8.ToArray()).Concat(Chunk("ELMT", Pack(0x0A000001))).ToArray()));
        Add([0xAB, 0xAB, 0xAB, 0xAB]);
        Add(Form("PARA", Chunk("NAME", "SFX_FIXTURE_TWO\0"u8.ToArray())
            .Concat(Chunk("ELMT", Pack(0x0A000002)))
            .Concat(Chunk("ELMT", Pack(0x0B000009))).ToArray()));
        Add(Chunk("SHDA", []));
        Add(Wave(0x0A000001, 1024, 0, (uint)wave0.Length));
        Add(Wave(0x0A000002, 600, (uint)wave0.Length, (uint)wave1.Length));
        Add(Chunk("AUDD", audio));
        var form = Form("SBNK", kids.ToArray());
        return new byte[0x800].Concat(form).ToArray();
    }

    public static byte[] Musx()
    {
        var nibbles = Enumerable.Range(0, 0x1000).Select(i => (byte)(i % 2 == 0 ? 0x71 : 0x17)).ToArray();
        var header = new byte[0x800];
        "MUSX"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 0x0F000001);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), 10);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)(0x800 + nibbles.Length));
        "PC__"u8.CopyTo(header.AsSpan(0x10));
        "DAT4"u8.CopyTo(header.AsSpan(0x40));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x44), (uint)nibbles.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x48), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x4C), 22050);
        return header.Concat(nibbles).ToArray();
    }

    public static byte[] Movie()
    {
        var frames = new byte[][]
        {
            [0xFF, 0xD8, 0xFF, 0x11, 0xFF, 0xD9],
            [0xFF, 0xD8, 0xFF, 0x22, 0x33, 0xFF, 0xD9],
            [0xFF, 0xD8, 0xFF, 0x44, 0xFF, 0xD9]
        };
        var header = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), 12);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), 5427);
        return header.Concat(frames.SelectMany(frame => frame)).ToArray();
    }

    private static void Header(Buf buf, uint hash)
    {
        buf.Ensure(0xC8);
        buf.Put(0, "MOEG"u8);
        buf.U32(4, hash);
        buf.U32(8, 252);
    }

    private static void HashArray(Buf buf, int field, int count, int data)
    {
        buf.U16(field, count);
        buf.U16(field + 2, 0);
        buf.I32(field + 4, data - (field + 4));
    }

    private static void WriteWeight(Buf buf, int offset, byte[] indices, float[] weights)
    {
        buf.Put(offset, indices);
        for (var i = 0; i < 4; i++)
        {
            buf.F32(offset + 4 + 4 * i, weights[i]);
        }
    }

    private readonly record struct AnimChunk(int Start, int End, List<(int Length, float[] Coefficients)>[][] Channels);

    private readonly record struct AnimSpec(uint Hash, int Frames, int Bones, int TranslationMask, (float X, float Y, float Z) Root, uint Skin, AnimChunk[] Chunks);

    private static AnimSpec Anim0()
    {
        List<(int, float[])> Seg(int length, params float[] coefficients) => [(length, Pad(coefficients))];
        var bone0 = new[]
        {
            Seg(3, 0.1f, 1f),
            Seg(3, 0f),
            Seg(3, 0f, 2f),
            [(1, Pad(0.1f)), (2, Pad(0f, 0.2f))],
            Seg(3, 0f),
            Seg(3, 0f)
        };
        var bone1 = new[]
        {
            Seg(3, 0f),
            Seg(3, 0.3f),
            Seg(3, 4f - 0.2f)
        };
        return new AnimSpec(0x83000000, 4, 2, 1, (0, 0, 0.5f), 0x8D000000, [new AnimChunk(0, 3, [bone0, bone1])]);
    }

    private static AnimSpec Anim1()
    {
        List<(int, float[])> Seg(int length, params float[] coefficients) => [(length, Pad(coefficients))];
        var longQx = new List<(int, float[])> { (60, Pad(0f, 0.5f)), (60, Pad(0.1f, 0f, 0.3f)), (40, Pad(0.2f, 0f, 0f, 0f, 0f, -0.1f)) };
        var chunk0 = new[] { longQx, Seg(160, 0f), Seg(160, 0.1f) };
        var chunk1 = new[] { Seg(49, 0.05f, 0.1f), Seg(49, 0f), Seg(49, 0.1f) };
        return new AnimSpec(0x83000001, 200, 1, 0, (0, 0, 0), 0xFFFFFFFF,
            [new AnimChunk(0, 149, [chunk0]), new AnimChunk(150, 199, [chunk1])]);
    }

    private static float[] Pad(params float[] values)
    {
        var coefficients = new float[6];
        values.CopyTo(coefficients, 0);
        return coefficients;
    }

    private static byte[] EncodeChunk(int bones, List<(int Length, float[] Coefficients)>[][] channels, int start, int span)
    {
        var seekCount = (span - 1) >> 7;
        var descriptors = new List<byte[]>();
        var floats = new List<float>();
        for (var bone = 0; bone < bones; bone++)
        {
            foreach (var segments in channels[bone])
            {
                var words = new List<ushort>();
                var values = new List<float[]>();
                var ends = new List<int>();
                var end = start;
                foreach (var segment in segments)
                {
                    ushort mask = 0;
                    var kept = new List<float>();
                    for (var coefficient = 0; coefficient < 6; coefficient++)
                    {
                        if (segment.Coefficients[coefficient] == 0f)
                        {
                            continue;
                        }

                        mask |= (ushort)(1 << coefficient);
                        kept.Add(segment.Coefficients[coefficient]);
                    }

                    words.Add((ushort)((segment.Length << 6) | mask));
                    values.Add(kept.ToArray());
                    end += segment.Length;
                    ends.Add(end);
                }

                var body = new MemoryStream();
                WriteU16(body, (ushort)values.Sum(item => item.Length));
                WriteU16(body, (ushort)(2 + 3 * seekCount + words.Count));
                for (var seek = 0; seek < seekCount; seek++)
                {
                    var target = start + 128 * (seek + 1);
                    var previous = start;
                    var consumed = 0;
                    var segmentIndex = 0;
                    for (; segmentIndex < ends.Count; segmentIndex++)
                    {
                        if (target <= ends[segmentIndex])
                        {
                            break;
                        }

                        previous = ends[segmentIndex];
                        consumed += values[segmentIndex].Length;
                    }

                    WriteU16(body, (ushort)consumed);
                    WriteU16(body, (ushort)previous);
                    WriteU16(body, (ushort)(2 + 3 * seekCount + segmentIndex));
                }

                foreach (var word in words)
                {
                    WriteU16(body, word);
                }

                descriptors.Add(body.ToArray());
                foreach (var value in values)
                {
                    floats.AddRange(value);
                }
            }
        }

        var joined = descriptors.SelectMany(item => item).ToArray();
        var size = 2 + joined.Length;
        var header = (size + 3) / 4;
        var chunk = new byte[header * 4 + floats.Count * 4];
        BinaryPrimitives.WriteUInt16LittleEndian(chunk, (ushort)header);
        joined.CopyTo(chunk, 2);
        for (var i = 0; i < floats.Count; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(chunk.AsSpan(header * 4 + i * 4), floats[i]);
        }

        return chunk;
    }

    private static byte[] Pack(params uint[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), values[i]);
        }

        return bytes;
    }

    private static void WriteU16(Stream stream, ushort value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteU32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteI32(Stream stream, int value) => WriteU32(stream, unchecked((uint)value));
}
