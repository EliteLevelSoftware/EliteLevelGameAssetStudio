using System.Buffers.Binary;

namespace EliteLevel.AssetStudio.Plugins.Diablo3.Tests;

/// <summary>Writes small synthetic SNO files in either byte order. Offsets are data offsets (file offset - 0x10).</summary>
internal sealed class SnoBuilder(bool big, int size)
{
    private readonly byte[] _data = new byte[size + SnoFile.Base];

    public bool Big { get; } = big;

    public byte[] Build(int sno, uint version)
    {
        WriteU32Absolute(0, SnoFile.Magic);
        WriteU32Absolute(4, version);
        U32(0, (uint)sno);
        return _data;
    }

    public void U32(int offset, uint value) => WriteU32Absolute(SnoFile.Base + offset, value);

    public void I32(int offset, int value) => U32(offset, (uint)value);

    public void F32(int offset, float value) => I32(offset, BitConverter.SingleToInt32Bits(value));

    public void Pointer(int offset, int target, int length)
    {
        I32(offset, target);
        I32(offset + 4, length);
    }

    public void I16(int offset, short value)
    {
        var span = _data.AsSpan(SnoFile.Base + offset, 2);
        if (Big)
        {
            BinaryPrimitives.WriteInt16BigEndian(span, value);
        }
        else
        {
            BinaryPrimitives.WriteInt16LittleEndian(span, value);
        }
    }

    public void Bytes(int offset, ReadOnlySpan<byte> bytes) => bytes.CopyTo(_data.AsSpan(SnoFile.Base + offset));

    private void WriteU32Absolute(int absolute, uint value)
    {
        var span = _data.AsSpan(absolute, 4);
        if (Big)
        {
            BinaryPrimitives.WriteUInt32BigEndian(span, value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span, value);
        }
    }
}
