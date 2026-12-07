using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using EliteLevel.AssetStudio.Plugins.Diablo3;

namespace EliteLevel.AssetStudio.Core.Tests;

public static class SyntheticArchives
{
    public static byte[] Cpk(IReadOnlyList<(string Name, byte[] Data)> files, int version, bool bigEndian, bool encrypt = false)
    {
        if (files.Count == 0)
        {
            throw new ArgumentException("A synthetic CPK needs at least one file.");
        }

        var decomp = files.Sum(file => file.Data.Length);
        var stream = new byte[decomp];
        var layout = new List<(string Name, int Offset, byte[] Data)>();
        var cursor = 0;
        foreach (var file in files)
        {
            layout.Add((file.Name, cursor, file.Data));
            file.Data.CopyTo(stream, cursor);
            cursor += file.Data.Length;
        }

        const int compSector = 0x4000;
        const int readSector = 0x10000;
        var headerSize = version == 7 ? 72 : 64;
        var maxSize = Math.Max(files.Max(file => file.Data.Length), 1);
        var fsBc = Math.Max(Highest(maxSize), 1);
        var flcntBc = 1;
        var flidxBc = Math.Max(Highest(Math.Max(files.Count - 1, 1)), 1);
        var locBc = Math.Max(Highest(Math.Max(decomp, 1)), 1);
        var rows = layout.Select(file => (Hash: CpkArchive.Fnv64(file.Name), file.Data.Length, LocCount: 1, LocIndex: layout.IndexOf(file), file.Name))
            .OrderBy(row => row.Hash)
            .ToArray();
        var locations = layout.Select(file => file.Offset).ToArray();

        var sfi = new BitWriter();
        foreach (var row in rows)
        {
            sfi.Write(row.Hash, 64);
            sfi.Write((ulong)row.Length, fsBc);
            sfi.Write(1, flcntBc);
            sfi.Write((ulong)row.LocIndex, flidxBc);
        }

        var locs = new BitWriter();
        foreach (var offset in locations)
        {
            locs.Write((ulong)offset, locBc);
        }

        var slots = new List<(int Offset, byte[] Slot)>();
        var position = 0;
        while (position < stream.Length)
        {
            var leading = slots.Count == 0;
            var prelude = leading ? 6 : 0;
            var (payload, consumed) = Fill(stream, position, compSector - prelude, bigEndian, encrypt);
            var slot = new byte[compSector];
            payload.CopyTo(slot, prelude);
            slots.Add((position, slot));
            position += consumed;
        }

        if (slots.Count == 0)
        {
            slots.Add((0, new byte[compSector]));
        }

        var csBc = locBc;
        var cs = new BitWriter();
        foreach (var slot in slots)
        {
            cs.Write((ulong)slot.Offset, csBc);
        }

        var dsBc = Math.Max(Highest(Math.Max(slots.Count, 1)), 1);
        var dsCount = decomp == 0 ? 0 : (decomp + compSector - 1) / compSector;
        var ds = new BitWriter();
        var sectorIndex = 0;
        for (var index = 0; index < dsCount; index++)
        {
            var at = index * compSector;
            while (sectorIndex + 1 < slots.Count && slots[sectorIndex + 1].Offset <= at)
            {
                sectorIndex++;
            }

            ds.Write((ulong)sectorIndex, dsBc);
        }

        var nameData = new List<byte>();
        var nameOffsets = new List<int>();
        foreach (var row in rows)
        {
            nameOffsets.Add(nameData.Count);
            nameData.AddRange(Encoding.Latin1.GetBytes(row.Name));
            nameData.Add(0);
        }

        var sfiBytes = sfi.Finish();
        var locBytes = locs.Finish();
        var csBytes = cs.Finish();
        var dsBytes = ds.Finish();
        var table = headerSize + sfiBytes.Length + locBytes.Length + csBytes.Length + dsBytes.Length + (rows.Length * 4) + nameData.Count;
        var blocks = Math.Max(1, (table + readSector - 1) / readSector);
        var first = readSector * blocks;
        if (first < table)
        {
            blocks++;
            first = readSector * blocks;
        }

        var output = new byte[first + (slots.Count * compSector)];
        void U32(int offset, uint value)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(offset), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset), value);
            }
        }

        void U64(int offset, ulong value)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteUInt64BigEndian(output.AsSpan(offset), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(offset), value);
            }
        }

        U32(0, CpkArchive.Magic);
        U32(4, (uint)version);
        U64(8, (ulong)decomp);
        U32(16, 2);
        U32(20, (uint)files.Count);
        U32(24, (uint)files.Count);
        U32(28, (uint)blocks);
        U32(32, (uint)fsBc);
        U32(36, (uint)flcntBc);
        U32(40, (uint)flidxBc);
        U32(44, (uint)locBc);
        U32(48, (uint)csBc);
        U32(52, (uint)dsBc);
        var cursorOut = headerSize;
        sfiBytes.CopyTo(output, cursorOut);
        cursorOut += sfiBytes.Length;
        locBytes.CopyTo(output, cursorOut);
        cursorOut += locBytes.Length;
        csBytes.CopyTo(output, cursorOut);
        cursorOut += csBytes.Length;
        dsBytes.CopyTo(output, cursorOut);
        cursorOut += dsBytes.Length;
        for (var i = 0; i < nameOffsets.Count; i++)
        {
            U32(cursorOut + (i * 4), (uint)nameOffsets[i]);
        }

        cursorOut += nameOffsets.Count * 4;
        nameData.CopyTo(output, cursorOut);
        for (var i = 0; i < slots.Count; i++)
        {
            slots[i].Slot.CopyTo(output, first + (i * compSector));
        }

        U32(56, Crc32(output.AsSpan(first)));
        if (version == 7)
        {
            U32(60, readSector);
            U32(64, compSector);
        }

        return output;
    }

    public static byte[] FlatToc((int Group, int Sno, string Name)[] entries)
    {
        var output = new byte[4 + (entries.Length * 136)];
        BinaryPrimitives.WriteInt32BigEndian(output, entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            var at = 4 + (i * 136);
            BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(at), entries[i].Group);
            BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(at + 4), entries[i].Sno);
            Encoding.Latin1.GetBytes(entries[i].Name).CopyTo(output, at + 8);
        }

        return output;
    }

    public static byte[] SegmentedToc(bool bigEndian, (int Group, int Sno, string Name)[] entries)
    {
        var records = entries.Length * 12;
        var names = new List<byte>();
        var rows = new List<byte>();
        foreach (var entry in entries)
        {
            var nameOffset = names.Count;
            void Put(int value)
            {
                var scratch = new byte[4];
                if (bigEndian)
                {
                    BinaryPrimitives.WriteInt32BigEndian(scratch, value);
                }
                else
                {
                    BinaryPrimitives.WriteInt32LittleEndian(scratch, value);
                }

                rows.AddRange(scratch);
            }

            Put(entry.Group);
            Put(entry.Sno);
            Put(nameOffset);
            names.AddRange(Encoding.Latin1.GetBytes(entry.Name));
            names.Add(0);
        }

        var body = CoreToc.SegmentedHeader + records + names.Count;
        var output = new byte[Math.Max(body, CoreToc.SegmentedHeader + 0x81)];
        void Word(int offset, int value)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(offset), value);
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(offset), value);
            }
        }

        Word(0, entries.Length);
        // An unused offset that is positive in big-endian and negative in little-endian,
        // so a little-endian-only reader rejects the header.
        Word((CoreToc.SegmentedGroups + 69) * 4, 0x80);
        rows.CopyTo(output, CoreToc.SegmentedHeader);
        names.CopyTo(output, CoreToc.SegmentedHeader + records);
        return output;
    }

    public static byte[] Prefetch(bool bigEndian, (int Group, int Sno) parent, (int Group, int Sno) dep)
    {
        var output = new byte[4 + 16 + 4 + 8];
        void Word(int offset, uint value)
        {
            if (bigEndian)
            {
                BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(offset), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset), value);
            }
        }

        Word(0, 1);
        Word(4, (uint)parent.Group);
        Word(8, (uint)parent.Sno);
        Word(12, 1);
        Word(16, 0);
        Word(20, 1);
        Word(24, (uint)dep.Group);
        Word(28, (uint)dep.Sno);
        return output;
    }

    public static byte[] LittlePrefetchThatRejectsBigEndian()
    {
        var file = Prefetch(false, (1, 7), (6, 9));
        return file;
    }

    public static byte[] ParamSfo(string titleId)
    {
        var key = Encoding.ASCII.GetBytes("TITLE_ID\0");
        var value = Encoding.ASCII.GetBytes(titleId + "\0");
        var keyStart = 20 + 16;
        var dataStart = keyStart + key.Length;
        var output = new byte[dataStart + value.Length];
        output[1] = 0x50;
        output[2] = 0x53;
        output[3] = 0x46;
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), 0x00000101);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(8), keyStart);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(12), dataStart);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(16), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(20), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(22), 0x0204);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(24), value.Length);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(28), value.Length);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(32), 0);
        key.CopyTo(output, keyStart);
        value.CopyTo(output, dataStart);
        return output;
    }

    private static (byte[] Payload, int Consumed) Fill(byte[] stream, int pos, int capacity, bool big, bool encrypt)
    {
        var limit = Math.Min(capacity - 6, 0x7FFF);
        var best = 0;
        byte[] bestCompressed = [];
        var lo = 1;
        var hi = Math.Min(stream.Length - pos, 0x40000);
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            var compressed = Compress(stream, pos, mid);
            if (encrypt)
            {
                compressed = Encrypt(compressed);
            }

            if (compressed.Length <= limit)
            {
                best = mid;
                bestCompressed = compressed;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        if (best == 0)
        {
            throw new InvalidOperationException("Could not pack a CPK sector.");
        }

        var payload = new byte[capacity];
        WriteU16(payload, 0, best & 0xFFFF, big);
        WriteU16(payload, 2, best >> 16, big);
        WriteU16(payload, 4, bestCompressed.Length | (encrypt ? 0x8000 : 0), big);
        bestCompressed.CopyTo(payload, 6);
        return (payload, best);
    }

    private static byte[] Compress(byte[] data, int offset, int count)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(data, offset, count);
        }

        return output.ToArray();
    }

    private static byte[] Encrypt(byte[] plain)
    {
        var key = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(key, 0x873AE8E53C11D761);
        var output = new byte[plain.Length];
        for (var i = 0; i < plain.Length; i++)
        {
            var keystream = i < 8 ? key[i] : output[i - 8];
            output[i] = (byte)(plain[i] ^ keystream);
        }

        return output;
    }

    private static void WriteU16(byte[] data, int offset, int value, bool big)
    {
        if (big)
        {
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), (ushort)value);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), (ushort)value);
        }
    }

    private static int Highest(int value)
    {
        var result = 0;
        while (value != 0)
        {
            value >>= 1;
            result++;
        }

        return result;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                var mask = (uint)-(crc & 1);
                crc = (crc >> 1) ^ (0xEDB88320u & mask);
            }
        }

        return ~crc;
    }

    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _current;
        private int _count;

        public void Write(ulong value, int bits)
        {
            for (var i = bits - 1; i >= 0; i--)
            {
                _current = (_current << 1) | (int)((value >> i) & 1);
                _count++;
                if (_count == 8)
                {
                    _bytes.Add((byte)_current);
                    _current = 0;
                    _count = 0;
                }
            }
        }

        public byte[] Finish()
        {
            if (_count > 0)
            {
                _bytes.Add((byte)((_current << (8 - _count)) & 0xFF));
                _current = 0;
                _count = 0;
            }

            return _bytes.ToArray();
        }
    }
}
