using System.Buffers.Binary;
using System.Numerics;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick.Tests;

/// <summary>Synthetic characters, skeletons, clips and AMAP tables in the game's layouts. No game bytes are used.</summary>
internal static class CharacterFixtures
{
    public const uint HeroName = 0xC0DE0001;
    public const uint WaveName = 0xC0DE0002;
    public const uint TextureName = 0xC0DE0003;
    public const uint HeadKey = 0xC0DE0004;
    public const uint MeshHash = 0xA0000001;
    public const uint RigHash = 0xA0000002;
    public const uint TextureHash = 0xA0000003;
    public const uint ClipHash = 0xA0000004;
    public const uint TableHash = 0xA0000005;

    /// <summary>
    /// A two-triangle strip skinned to hier bones 1 and 3 (skin bitmask 0b1010), one four-qword
    /// vertex and three three-qword vertices, then a UV-only redraw chain the reader must skip.
    /// </summary>
    public static byte[] Mesh()
    {
        short[][] rows =
        [
            [4, 4, 0, 1],                 // header: 4 indices, 4 vertices, 1 four-qword vertex
            [0, 0, 0, 0], [0, 0, 3072, 1024], [0, 0, 0, 0], [0, 4, -4, -4],
            [16, 0, 0, 0], [4096, 0, 4096, 1], [0, 0, 0, -4],
            [0, 0, 16, 4], [0, 4096, 4096, 2], [0, 0, 0, -4],
            [16, 0, 16, 4], [4096, 4096, 2048, 3], [0, 0, 0, 0],
        ];
        var chain = new MemoryStream();
        void Word(uint value)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(b, value);
            chain.Write(b);
        }

        void Short(short value)
        {
            Span<byte> b = stackalloc byte[2];
            BinaryPrimitives.WriteInt16LittleEndian(b, value);
            chain.Write(b);
        }

        void Header()
        {
            Word(0x0100_0404);
            Word(0x0300_0000);
            Word(0x0200_0100);
            Word(0x0400_0200);
        }

        Header();
        Word(0x6D00_0000u | ((uint)rows.Length << 16));
        foreach (var row in rows)
        {
            foreach (var value in row)
            {
                Short(value);
            }
        }

        Word(0x6D00_0000u | (1u << 16) | 127);
        Short(unchecked((short)0x8000));
        Short(unchecked((short)0x8001));
        Short(2);
        Short(3);
        Word(0x1700_0000);

        // UV-only redraw: STCYCL 1/3, header to 0, V3-16 to 3.
        Header();
        Word(0x0100_0301);
        Word(0x6D00_0000u | (1u << 16));
        for (var i = 0; i < 4; i++)
        {
            Short(0);
        }

        Word(0x6900_0000u | (1u << 16) | 3);
        for (var i = 0; i < 4; i++)
        {
            Short(0);
        }

        Word(0x1700_0000);
        var vif = chain.ToArray();
        var output = new byte[0xA0 + vif.Length];
        BinaryPrimitives.WriteInt32LittleEndian(output, Nm40Model.Magic);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(8), 2);
        for (var i = 0; i < 3; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan(0x50 + (i * 4)), 1f / 16f);
        }

        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0x5C), 1);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0x60), 0x80 / 16);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0x6C), 0x90 / 16);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(0x80), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(0x82), 3);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(0x88), 1);
        output[0x90] = 0b1010;
        vif.CopyTo(output, 0xA0);
        return output;
    }

    /// <summary>Root, spine (0,0,1), head (0,0,2) and an arm (1,0,1), Z-up like the game.</summary>
    public static byte[] Rig() => AnizSkeleton.Build(
    [
        (-1, Vector3.Zero),
        (0, new Vector3(0, 0, 1)),
        (1, new Vector3(0, 0, 2)),
        (1, new Vector3(1, 0, 1)),
    ], ["Hero_Wave"]);

    /// <summary>One second: the spine turns 90° about Z and the root moves one unit along X.</summary>
    public static byte[] Clip() => AdatClip.Build(4, 1000, new Dictionary<int, ((int, short, short, short)[], (int, short, short, short)[])>
    {
        [0] = ([], [(0, 0, 0, 0), (1000, 128, 0, 0)]),
        [1] = ([(0, 0, 0, 0), (1000, 0, 0, 23170)], []),
    });

    /// <summary>A 32×16 linear 8-bit texture.</summary>
    public static byte[] Texture()
    {
        var palette = new byte[1024];
        for (var i = 0; i < 256; i++)
        {
            palette[(i * 4) + 3] = 0x80;
        }

        return PbTexture.Build(32, 16, 4, palette, new byte[32 * 16]);
    }

    /// <summary>
    /// A 16×32 IPU-compressed texture: a grey macroblock whose first luma block carries one
    /// horizontal-frequency coefficient, then a black (transparent) macroblock below it.
    /// </summary>
    public static byte[] CompressedTexture()
    {
        var bits = new List<int>();
        void Put(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                bits.Add((value >> i) & 1);
            }
        }

        int[][] lumaSizes = [[4, 3], [0, 2], [1, 2], [5, 3], [6, 3], [14, 4], [30, 5], [62, 6], [126, 7], [254, 8]];
        int[][] chromaSizes = [[0, 2], [1, 2], [2, 2], [6, 3], [14, 4], [30, 5], [62, 6], [126, 7], [254, 8]];
        void Dc(int diff, bool luma)
        {
            var size = diff == 0 ? 0 : 32 - BitOperations.LeadingZeroCount((uint)Math.Abs(diff));
            var code = (luma ? lumaSizes : chromaSizes)[size];
            Put(code[0], code[1]);
            if (size > 0)
            {
                Put(diff > 0 ? diff : diff + (1 << size) - 1, size);
            }
        }

        // Macroblock 0: type "01" with quantiser code 31, luma 128 -> 200.
        Put(0b01, 2);
        Put(31, 5);
        Dc(72, true);
        Put(0b110, 3); // run 0, level +1 at zig-zag 1 (horizontal frequency 1)
        Put(0b10, 2);
        for (var b = 1; b < 4; b++)
        {
            Dc(0, true);
            Put(0b10, 2);
        }

        for (var b = 0; b < 2; b++)
        {
            Dc(0, false);
            Put(0b10, 2);
        }

        // Macroblock 1: address "1", type "1", luma 200 -> 0.
        Put(0b11, 2);
        Dc(-200, true);
        Put(0b10, 2);
        for (var b = 1; b < 4; b++)
        {
            Dc(0, true);
            Put(0b10, 2);
        }

        for (var b = 0; b < 2; b++)
        {
            Dc(0, false);
            Put(0b10, 2);
        }

        while (bits.Count % 8 != 0)
        {
            bits.Add(0);
        }

        var stream = new List<byte>();
        for (var i = 0; i < bits.Count; i += 8)
        {
            var value = 0;
            for (var j = 0; j < 8; j++)
            {
                value = (value << 1) | bits[i + j];
            }

            stream.Add((byte)value);
        }

        stream.AddRange([0, 0, 1, 0xB0]);
        return PbTexture.Build(16, 32, 0, [], stream.ToArray());
    }

    public static byte[] Table() => AmapFile.Build(
    [
        (HeroName, "Hero"),
        (WaveName, "Hero_Wave"),
        (TextureName, "Hero_tex"),
        (HeadKey, "headtexture"),
        (TextureHash, "Hero_tex"),
    ],
    [
        (HeroName, AmapFile.CharacterType, [(AmapFile.MeshKey, MeshHash), (AmapFile.AnimKey, RigHash), (AmapFile.TextureKey, TextureHash)]),
        (WaveName, AmapFile.AnimationType, [(AmapFile.AnimKey, ClipHash)]),
    ]);

    public static byte[] Archive() => AwadArchive.Build(
    [
        (TextureHash, AssetTypes.Texture, Texture()),
        (MeshHash, AssetTypes.Character, Mesh()),
        (RigHash, AssetTypes.Aniz, Rig()),
        (ClipHash, AssetTypes.Adat, Clip()),
        (TableHash, AssetTypes.Amap, Table()),
    ]);
}
