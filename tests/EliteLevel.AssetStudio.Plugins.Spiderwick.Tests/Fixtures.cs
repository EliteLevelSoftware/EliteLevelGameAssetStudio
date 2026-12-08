using System.Buffers.Binary;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick.Tests;

/// <summary>Builds small synthetic files in the game's layouts. No game bytes are used.</summary>
internal static class Fixtures
{
    /// <summary>A 4x2 8-bit texture whose palette is stored in CSM1 order with PS2 alpha.</summary>
    public static byte[] Texture8()
    {
        var palette = new byte[256 * 4];
        for (var i = 0; i < 256; i++)
        {
            var stored = PbTexture.Csm1(i);
            palette[(stored * 4) + 0] = (byte)i;
            palette[(stored * 4) + 1] = (byte)(255 - i);
            palette[(stored * 4) + 2] = 7;
            palette[(stored * 4) + 3] = 0x80;
        }

        byte[] pixels = [0, 8, 16, 24, 1, 9, 17, 255];
        return PbTexture.Build(4, 2, 4, palette, pixels);
    }

    /// <summary>A 4x1 4-bit texture.</summary>
    public static byte[] Texture4()
    {
        var palette = new byte[16 * 4];
        for (var i = 0; i < 16; i++)
        {
            palette[i * 4] = (byte)(i * 16);
            palette[(i * 4) + 3] = 0xFF;
        }

        byte[] pixels = [0x21, 0xF3];
        return PbTexture.Build(4, 1, 6, palette, pixels);
    }

    /// <summary>VIF writer for the chains the game sends to VU1.</summary>
    public sealed class Vif
    {
        private readonly MemoryStream _out = new();

        public byte[] ToArray() => _out.ToArray();

        public Vif Code(int cmd, int imm = 0, int num = 0)
        {
            Span<byte> word = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(word, (uint)((cmd << 24) | (num << 16) | (imm & 0xFFFF)));
            _out.Write(word);
            return this;
        }

        public Vif Cycle(int cl, int wl) => Code(0x01, (wl << 8) | cl);

        public Vif Gif(int vertices)
        {
            Code(0x6C, 0xC000, 1);
            Span<byte> tag = stackalloc byte[16];
            BinaryPrimitives.WriteUInt16LittleEndian(tag, (ushort)(0x8000 | vertices));
            tag[7] = 0x30;
            tag[8] = 0x12;
            tag[9] = 0x04;
            _out.Write(tag);
            return this;
        }

        public Vif Floats(int cmd, int address, int count, params float[] values)
        {
            Code(cmd, 0xC000 | address, count);
            Span<byte> b = stackalloc byte[4];
            foreach (var value in values)
            {
                BinaryPrimitives.WriteSingleLittleEndian(b, value);
                _out.Write(b);
            }

            return this;
        }

        public Vif Shorts(int address, params ushort[] values)
        {
            Code(0x69, 0xC000 | address, values.Length / 3);
            Span<byte> b = stackalloc byte[2];
            foreach (var value in values)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(b, value);
                _out.Write(b);
            }

            Pad();
            return this;
        }

        public Vif Bytes(int cmd, int address, int count, params byte[] values)
        {
            Code(cmd, 0x8000 | address, count);
            _out.Write(values);
            Pad();
            return this;
        }

        public Vif Mask()
        {
            Code(0x20);
            _out.Write([0x3F, 0x3F, 0x3F, 0x3F]);
            return this;
        }

        public Vif Kick() => Code(0x17);

        private void Pad()
        {
            while (_out.Length % 4 != 0)
            {
                _out.WriteByte(0);
            }
        }
    }

    /// <summary>
    /// A prop with one textured quad strip (4 vertices, 2 triangles) in the props layout,
    /// plus a reflection-pass batch without UVs that the reader should not draw.
    /// </summary>
    public static byte[] Prop()
    {
        var vif = new Vif()
            .Floats(0x68, 0, 2, 1, 1, 1, -1, -1, -1)
            .Code(0x14, 0x5A)
            .Gif(4)
            .Cycle(3, 1)
            .Code(0x05, 1)
            .Shorts(1, 0, 0, 0, 65535, 0, 0, 0, 65535, 0, 65535, 65535, 0)
            .Mask()
            .Bytes(0x62, 1, 4, 0x80, 0x80, 0, 0)
            .Code(0x05, 0)
            .Floats(0x64, 2, 4, 0, 0, 1, 0, 0, 1, 1, 1)
            .Floats(0x68, 3, 4, 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1)
            .Kick()
            .Gif(3)
            .Cycle(2, 1)
            .Floats(0x68, 1, 3, 0, 0, 0, 1, 0, 0, 0, 1, 0)
            .Mask()
            .Bytes(0x62, 1, 3, 0x80, 0x80, 0)
            .Floats(0x68, 2, 3, 0, 0, 1, 0, 0, 1, 0, 0, 1)
            .Kick()
            .Cycle(1, 1)
            .ToArray();

        var texture = Texture8();
        var vifEnd = 0x190 + vif.Length;
        var group = (vifEnd + 15) / 16 * 16;
        var textureOffset = group + 0x80;
        var output = new byte[textureOffset + texture.Length];
        "PSPB"u8.CopyTo(output);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), 12);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(8), output.Length);
        float[] bounds = [-1, 0, 2, 1, 4, 6];
        for (var i = 0; i < bounds.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan(0x30 + (i * 4)), bounds[i]);
        }

        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0x58), textureOffset);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0x140), group);
        vif.CopyTo(output, 0x190);
        texture.CopyTo(output, textureOffset);
        return output;
    }

    /// <summary>A level with one world-layout batch: a 5-vertex strip that restarts at vertex 3.</summary>
    public static byte[] World()
    {
        var vif = new Vif()
            .Gif(5)
            .Cycle(3, 1)
            .Floats(0x68, 1, 5, 0, 0, 0, 1, 0, 0, 0, 1, 0, 5, 5, 5, 6, 5, 5)
            .Mask()
            .Bytes(0x62, 1, 5, 0x80, 0x80, 0, 0x80, 0x80)
            .Floats(0x64, 2, 5, 0, 0, 1, 0, 0, 1, 0, 0, 1, 0)
            .Bytes(0x6E, 3, 5, Enumerable.Repeat((byte)0x40, 20).ToArray())
            .Kick()
            .Cycle(1, 1)
            .ToArray();
        var texture = Texture4();
        var output = new byte[0x1000 + vif.Length + 0x100 + texture.Length];
        "PSWB"u8.CopyTo(output);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), 0x3C);
        vif.CopyTo(output, 0x1000);
        var textureOffset = (0x1000 + vif.Length + 0xFF) / 0x100 * 0x100;
        texture.CopyTo(output, textureOffset);
        return output;
    }

    public static byte[] Archive() => AwadArchive.Build(
    [
        (0x11111111, AssetTypes.Texture, Texture8()),
        (0x22222222, AssetTypes.Prop, Prop()),
        (0x33333333, 0x690BE5E8, "STRI"u8.ToArray()),
    ]);
}
