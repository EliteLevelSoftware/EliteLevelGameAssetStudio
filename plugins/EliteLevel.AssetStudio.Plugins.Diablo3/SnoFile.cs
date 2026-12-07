using System.Buffers.Binary;

namespace EliteLevel.AssetStudio.Plugins.Diablo3;

/// <summary>
/// A console SNO file: a 16-byte container header (0xDEADBEEF in the file's byte order) and the SNO data.
/// Offsets stored in the data count from the start of the data, so every read here adds 0x10.
/// Reads are bounds-checked and throw <see cref="InvalidDataException"/>.
/// </summary>
public sealed class SnoFile
{
    public const int Base = 0x10;
    public const uint Magic = 0xDEADBEEF;

    public SnoFile(byte[] data)
    {
        if (data.Length < 0x40)
        {
            throw new InvalidDataException($"SNO file is only {data.Length} bytes.");
        }

        if (BinaryPrimitives.ReadUInt32BigEndian(data) == Magic)
        {
            BigEndian = true;
        }
        else if (BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic)
        {
            throw new InvalidDataException("Not an SNO file: the 0xDEADBEEF header is missing.");
        }

        Data = data;
        Version = U32At(4);
        SnoId = (int)U32(0);
    }

    public byte[] Data { get; }

    public bool BigEndian { get; }

    public uint Version { get; }

    public int SnoId { get; }

    public uint U32(int offset) => U32At(Base + offset);

    public int I32(int offset) => (int)U32(offset);

    public float F32(int offset) => BitConverter.Int32BitsToSingle(I32(offset));

    public short I16(int offset)
    {
        var span = Span(offset, 2);
        return BigEndian ? BinaryPrimitives.ReadInt16BigEndian(span) : BinaryPrimitives.ReadInt16LittleEndian(span);
    }

    public ushort U16(int offset) => (ushort)I16(offset);

    /// <summary>A (offset, byte size) pair that must point inside the file.</summary>
    public (int Offset, int Size) Pointer(int offset)
    {
        var target = I32(offset);
        var size = I32(offset + 4);
        if (size == 0)
        {
            return (target, 0);
        }

        if (target < 0 || size < 0 || (long)Base + target + size > Data.Length)
        {
            throw new InvalidDataException($"Pointer at 0x{offset:X} runs past the end of the file.");
        }

        return (target, size);
    }

    public ReadOnlySpan<byte> Span(int offset, int length)
    {
        if (offset < 0 || length < 0 || (long)Base + offset + length > Data.Length)
        {
            throw new InvalidDataException($"Read of {length} bytes at 0x{offset:X} runs past the end of the file.");
        }

        return Data.AsSpan(Base + offset, length);
    }

    private uint U32At(int absolute)
    {
        if (absolute < 0 || absolute + 4 > Data.Length)
        {
            throw new InvalidDataException($"Read at 0x{absolute:X} runs past the end of the file.");
        }

        var span = Data.AsSpan(absolute, 4);
        return BigEndian ? BinaryPrimitives.ReadUInt32BigEndian(span) : BinaryPrimitives.ReadUInt32LittleEndian(span);
    }
}
