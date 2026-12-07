// Copyright (c) 2026 Krzysztof Janiszewski
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.
//
// C# port by Elite Level Software of cpklib.py from D3CPKUnpack (reader path).

using System.Buffers.Binary;
using System.IO.Compression;

namespace EliteLevel.AssetStudio.Plugins.Diablo3;

public sealed class RawCutsceneException : IOException
{
    public RawCutsceneException()
        : base("Raw cutscene archive (fmt_const 0). The payload is not zlib sectors.")
    {
    }
}

public sealed record CpkEntry(string Name, int Size, ulong Hash, int LocIndex, int LocCount, long Offset);

public sealed class CpkHeader
{
    public int Version { get; init; }
    public long DecompFs { get; init; }
    public int FileCount { get; init; }
    public int LocCount { get; init; }
    public int HeaderSector { get; init; }
    public int FsBc { get; init; }
    public int FlcntBc { get; init; }
    public int FlidxBc { get; init; }
    public int LocBc { get; init; }
    public int Cs2DoBc { get; init; }
    public int Ds2CsBc { get; init; }
    public uint SectorCrc32 { get; init; }
    public int ReadSector { get; init; }
    public int CompSector { get; init; }
    public int HeaderSize { get; init; }
    public bool BigEndian { get; init; }
    public int FmtConst { get; init; }
    public int FirstSector { get; init; }
}

/// <summary>Read-only Blizzard CPK (not CRI CPK). Versions 6 and 7, either byte order.</summary>
public sealed class CpkArchive : IDisposable
{
    public const uint Magic = 0xA1B2C3D4;

    private readonly Stream _stream;
    private readonly byte[] _prefix;
    private readonly long[] _cs2Do;
    private readonly bool _cs2DoIncreasing;
    private readonly Dictionary<int, byte[]> _sectorCache = new();
    private readonly Queue<int> _sectorOrder = new();

    private CpkArchive(Stream stream, byte[] prefix, CpkHeader header, IReadOnlyList<CpkEntry> entries, long[] cs2Do, int compSectorCount)
    {
        _stream = stream;
        _prefix = prefix;
        Header = header;
        Entries = entries;
        _cs2Do = cs2Do;
        CompSectorCount = compSectorCount;
        _cs2DoIncreasing = true;
        for (var i = 1; i < cs2Do.Length; i++)
        {
            // Repeated starts are allowed: some Switch CPKs open with an empty sector at 0.
            if (cs2Do[i - 1] > cs2Do[i])
            {
                _cs2DoIncreasing = false;
                break;
            }
        }
    }

    public CpkHeader Header { get; }

    public IReadOnlyList<CpkEntry> Entries { get; }

    public int CompSectorCount { get; }

    public static CpkArchive Open(Stream stream)
    {
        Stream owned = stream;
        try
        {
            if (!stream.CanSeek)
            {
                var copy = new MemoryStream();
                stream.CopyTo(copy);
                stream.Dispose();
                copy.Position = 0;
                owned = copy;
            }

            return OpenCore(owned);
        }
        catch
        {
            owned.Dispose();
            throw;
        }
    }

    private static CpkArchive OpenCore(Stream stream)
    {
        if (stream.Length < 64)
        {
            throw new InvalidDataException($"Not a CPK archive: only {stream.Length} bytes long.");
        }

        var probe = new byte[(int)Math.Min(72, stream.Length)];
        stream.Position = 0;
        stream.ReadExactly(probe);
        var header = ParseHeader(probe, stream.Length);
        var prefixLength = header.FirstSector;
        if (prefixLength < header.HeaderSize)
        {
            prefixLength = (int)Math.Min(stream.Length, int.MaxValue);
        }

        if (prefixLength > 64 * 1024 * 1024)
        {
            throw new InvalidDataException("CPK tables claim an implausible offset.");
        }

        if (stream.Length < prefixLength)
        {
            throw new InvalidDataException("CPK file ends before its first compressed sector.");
        }

        var prefix = new byte[prefixLength];
        stream.Position = 0;
        stream.ReadExactly(prefix);
        var (entries, cs2Do, sectors) = ParseTables(prefix, header, stream.Length);
        return new CpkArchive(stream, prefix, header, entries, cs2Do, sectors);
    }

    public byte[] Read(CpkEntry entry)
    {
        if (entry.LocCount == 0 || entry.Size == 0)
        {
            return [];
        }

        if (_cs2DoIncreasing && entry.Offset + (long)entry.Size <= Header.DecompFs)
        {
            return ReadRange(entry.Offset, entry.Size);
        }

        var stream = BuildGlobalStream();
        if (entry.Offset + entry.Size > stream.Length)
        {
            throw new IOException($"Entry '{entry.Name}' exceeds the decompressed stream.");
        }

        return stream.AsSpan((int)entry.Offset, entry.Size).ToArray();
    }

    public byte[] ReadContainerBytes()
    {
        var data = new byte[_stream.Length];
        _stream.Position = 0;
        _stream.ReadExactly(data);
        return data;
    }

    public CpkEntry? Find(string name)
    {
        foreach (var entry in Entries)
        {
            if (entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }

    public void Dispose() => _stream.Dispose();

    private byte[] ReadRange(long offset, int size)
    {
        var output = new byte[size];
        var end = offset + size;
        var index = 0;
        for (var i = 0; i < CompSectorCount; i++)
        {
            if (_cs2Do[i] <= offset)
            {
                index = i;
            }
            else
            {
                break;
            }
        }

        while (index > 0 && _cs2Do[index - 1] == _cs2Do[index])
        {
            index--;
        }

        for (var sector = index; sector < CompSectorCount && _cs2Do[sector] < end; sector++)
        {
            var bytes = LoadSector(sector);
            var start = _cs2Do[sector];
            var lo = Math.Max(start, offset);
            var hi = Math.Min(start + bytes.Length, end);
            if (lo < hi)
            {
                bytes.AsSpan((int)(lo - start), (int)(hi - lo)).CopyTo(output.AsSpan((int)(lo - offset)));
            }
        }

        return output;
    }

    private byte[] BuildGlobalStream()
    {
        var length = (int)Math.Min(Header.DecompFs, 512L * 1024 * 1024);
        var buffer = new byte[Math.Max(length, 0)];
        for (var sector = 0; sector < CompSectorCount; sector++)
        {
            var bytes = LoadSector(sector);
            var target = _cs2Do[sector];
            var count = (int)Math.Min(bytes.Length, Math.Max(0, buffer.Length - target));
            if (count > 0)
            {
                bytes.AsSpan(0, count).CopyTo(buffer.AsSpan((int)target));
            }
        }

        return buffer;
    }

    private byte[] LoadSector(int sector)
    {
        if (_sectorCache.TryGetValue(sector, out var cached))
        {
            return cached;
        }

        var bytes = DecompressSector(sector);
        _sectorCache[sector] = bytes;
        _sectorOrder.Enqueue(sector);
        if (_sectorOrder.Count > 16)
        {
            _sectorCache.Remove(_sectorOrder.Dequeue());
        }

        return bytes;
    }

    private byte[] DecompressSector(int sector)
    {
        var slot = Header.CompSector;
        var start = Header.FirstSector + (long)sector * slot;
        var available = (int)Math.Min(slot, Math.Max(0, _stream.Length - start));
        var data = new byte[available];
        if (available > 0)
        {
            _stream.Position = start;
            _stream.ReadExactly(data);
        }

        var position = 0;
        if (sector == 0 && data.Length >= 6 && data.AsSpan(0, 6).SequenceEqual(new byte[6]))
        {
            position = 6;
        }

        using var output = new MemoryStream();
        while (position + 6 <= data.Length)
        {
            var nlow = ReadU16(data, position);
            var nhigh = ReadU16(data, position + 2);
            var zsizeRaw = ReadU16(data, position + 4);
            if (zsizeRaw == 0)
            {
                break;
            }

            var encrypted = (zsizeRaw & 0x8000) != 0;
            var zsize = zsizeRaw & 0x7FFF;
            var decompSize = (nhigh << 16) | nlow;
            var dataStart = position + 6;
            if (dataStart + zsize > data.Length)
            {
                break;
            }

            var chunk = data.AsSpan(dataStart, zsize).ToArray();
            if (encrypted)
            {
                chunk = Decrypt(chunk);
            }

            var inflated = Inflate(chunk, decompSize);
            output.Write(inflated);
            position = dataStart + zsize;
        }

        return output.ToArray();
    }

    private int ReadU16(byte[] data, int offset) =>
        Header.BigEndian
            ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset))
            : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));

    private static byte[] Inflate(byte[] chunk, int expected)
    {
        if (expected < 0 || expected > 16 * 1024 * 1024)
        {
            return new byte[Math.Clamp(expected, 0, 0)];
        }

        using var output = new MemoryStream();
        try
        {
            using var input = new MemoryStream(chunk, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            var buffer = new byte[8192];
            int read;
            while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0 && output.Length < expected)
            {
                var count = (int)Math.Min(read, expected - output.Length);
                output.Write(buffer, 0, count);
            }
        }
        catch (InvalidDataException)
        {
            // A truncated tail is padded. A corrupt chunk becomes zeros of the declared size.
        }

        var decoded = output.ToArray();
        if (decoded.Length == expected)
        {
            return decoded;
        }

        if (decoded.Length == 0)
        {
            return new byte[expected];
        }

        if (decoded.Length > expected)
        {
            return decoded.AsSpan(0, expected).ToArray();
        }

        var padded = new byte[expected];
        decoded.CopyTo(padded, 0);
        return padded;
    }

    private static byte[] Decrypt(byte[] ciphertext)
    {
        var key = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(key, 0x873AE8E53C11D761);
        var output = new byte[ciphertext.Length];
        for (var i = 0; i < ciphertext.Length; i++)
        {
            var streamByte = i < 8 ? key[i] : ciphertext[i - 8];
            output[i] = (byte)(ciphertext[i] ^ streamByte);
        }

        return output;
    }

    private static CpkHeader ParseHeader(byte[] data, long length)
    {
        var magicBe = BinaryPrimitives.ReadUInt32BigEndian(data);
        var magicLe = BinaryPrimitives.ReadUInt32LittleEndian(data);
        bool big;
        if (magicBe == Magic)
        {
            big = true;
        }
        else if (magicLe == Magic)
        {
            big = false;
        }
        else
        {
            throw new InvalidDataException($"Not a CPK archive: magic was 0x{magicBe:X8}.");
        }

        uint U32(int offset) => big
            ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset))
            : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
        ulong U64(int offset) => big
            ? BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset))
            : BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset));

        var version = (int)U32(4);
        var decomp = (long)U64(8);
        var fmt = (int)U32(16);
        var fileCount = (int)U32(20);
        var locCount = (int)U32(24);
        var headerSector = (int)U32(28);
        var readSector = 0x10000;
        var compSector = 0x4000;
        var headerSize = 64;
        if (version == 6)
        {
            // Fixed sector sizes.
        }
        else if (version == 7)
        {
            if (data.Length < 72)
            {
                throw new InvalidDataException("CPK v7 header is truncated.");
            }

            readSector = (int)U32(60);
            compSector = (int)U32(64);
            headerSize = 72;
        }
        else
        {
            throw new InvalidDataException($"Unsupported CPK version {version}.");
        }

        if (fileCount is < 0 or > 10_000_000 || decomp is < 0 or > 100_000_000_000)
        {
            throw new InvalidDataException("Implausible CPK header. The byte order may not match this build.");
        }

        if (readSector <= 0 || compSector <= 0)
        {
            throw new InvalidDataException("CPK sector size is zero.");
        }

        var first = fmt == 10
            ? headerSector
            : AlignFirstSector(readSector, headerSector);
        if (fmt == 0 && length - (long)headerSector * readSector == decomp)
        {
            throw new RawCutsceneException();
        }

        return new CpkHeader
        {
            Version = version,
            DecompFs = decomp,
            FileCount = fileCount,
            LocCount = locCount,
            HeaderSector = headerSector,
            FsBc = (int)U32(32),
            FlcntBc = (int)U32(36),
            FlidxBc = (int)U32(40),
            LocBc = (int)U32(44),
            Cs2DoBc = (int)U32(48),
            Ds2CsBc = (int)U32(52),
            SectorCrc32 = U32(56),
            ReadSector = readSector,
            CompSector = compSector,
            HeaderSize = headerSize,
            BigEndian = big,
            FmtConst = fmt,
            FirstSector = first
        };
    }

    private static int AlignFirstSector(int readSector, int headerSector)
    {
        var first = (readSector * (long)headerSector) & 0xFFFF0000;
        if (readSector != 0 && first % readSector != 0)
        {
            first += readSector;
        }

        return (int)first;
    }

    private static (List<CpkEntry> Entries, long[] Cs2Do, int Sectors) ParseTables(byte[] data, CpkHeader header, long length)
    {
        var entryBits = 64 + header.FsBc + header.FlcntBc + header.FlidxBc;
        var sfiBytes = (header.FileCount * (long)entryBits + 7) / 8;
        var position = header.HeaderSize;
        var rows = new List<(ulong Hash, int Size, int LocCount, int LocIndex)>(header.FileCount);
        for (var i = 0; i < header.FileCount; i++)
        {
            var bit = (int)(i * (long)entryBits);
            var hash = ReadBits(data, position, bit, 64);
            bit += 64;
            var size = (int)ReadBits(data, position, bit, header.FsBc);
            bit += header.FsBc;
            var locCount = (int)ReadBits(data, position, bit, header.FlcntBc);
            bit += header.FlcntBc;
            var locIndex = (int)ReadBits(data, position, bit, header.FlidxBc);
            rows.Add((hash, size, locCount, locIndex));
        }

        position += (int)sfiBytes;
        var locations = new long[Math.Max(0, header.LocCount)];
        for (var i = 0; i < locations.Length; i++)
        {
            locations[i] = (long)ReadBits(data, position, i * (long)header.LocBc, header.LocBc);
        }

        position += (int)((header.LocBc * (long)header.LocCount + 7) / 8);
        var sectors = header.CompSector == 0
            ? 0
            : (int)((header.CompSector + length - 1 - header.FirstSector) / header.CompSector);
        if (sectors < 0)
        {
            sectors = 0;
        }

        var cs2Do = new long[sectors];
        for (var i = 0; i < sectors; i++)
        {
            cs2Do[i] = (long)ReadBits(data, position, i * (long)header.Cs2DoBc, header.Cs2DoBc);
        }

        position += (int)((sectors * (long)header.Cs2DoBc + 7) / 8);
        var dsBits = header.Ds2CsBc > 0 ? header.Ds2CsBc : HighestBit(sectors);
        var dsCount = header.CompSector == 0 ? 0 : (header.DecompFs + header.CompSector - 1) / header.CompSector;
        position += (int)((dsBits * dsCount + 7) / 8);

        var nameOffsets = new int[header.FileCount];
        for (var i = 0; i < header.FileCount; i++)
        {
            var at = position + (i * 4);
            if (at + 4 > data.Length)
            {
                throw new InvalidDataException("CPK name table runs past the header.");
            }

            nameOffsets[i] = header.BigEndian
                ? BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at))
                : BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
        }

        position += header.FileCount * 4;
        var names = new string[header.FileCount];
        for (var i = 0; i < header.FileCount; i++)
        {
            var start = position + nameOffsets[i];
            if (start < 0 || start > data.Length)
            {
                names[i] = "";
                continue;
            }

            var end = Array.IndexOf(data, (byte)0, start);
            if (end < 0)
            {
                end = Math.Min(data.Length, start + 256);
            }

            names[i] = System.Text.Encoding.Latin1.GetString(data, start, end - start);
        }

        var hashToRow = new Dictionary<ulong, int>();
        for (var i = 0; i < rows.Count; i++)
        {
            hashToRow.TryAdd(rows[i].Hash, i);
        }

        var entries = new List<CpkEntry>();
        foreach (var name in names)
        {
            var hash = Fnv64(name);
            if (!hashToRow.TryGetValue(hash, out var rowIndex))
            {
                continue;
            }

            var row = rows[rowIndex];
            var offset = row.LocCount > 0 && row.LocIndex >= 0 && row.LocIndex < locations.Length
                ? locations[row.LocIndex]
                : 0;
            entries.Add(new CpkEntry(name, row.Size, row.Hash, row.LocIndex, row.LocCount, offset));
        }

        return (entries, cs2Do, sectors);
    }

    public static ulong Fnv64(string name)
    {
        ulong hash = 0xCBF29CE484222325;
        foreach (var value in System.Text.Encoding.ASCII.GetBytes(name.ToLowerInvariant()))
        {
            hash = 0x100000001B3 * (hash ^ value);
        }

        return hash;
    }

    private static ulong ReadBits(byte[] buffer, int baseOffset, long bitPos, int count)
    {
        if (count <= 0)
        {
            return 0;
        }

        ulong result = 0;
        for (var i = 0; i < count; i++)
        {
            var absolute = baseOffset + (int)((bitPos + i) >> 3);
            var bit = absolute >= 0 && absolute < buffer.Length
                ? (buffer[absolute] >> (int)(7 - ((bitPos + i) & 7))) & 1
                : 0;
            result = (result << 1) | (uint)bit;
        }

        return result;
    }

    private static int HighestBit(int value)
    {
        var result = 0;
        var current = value;
        while (current != 0)
        {
            current >>= 1;
            result++;
        }

        return result;
    }
}
