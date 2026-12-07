using System.Buffers.Binary;
using System.Text;

namespace EliteLevel.AssetStudio.Core;

/// <summary>Plaintext title identifiers. Nothing here decrypts an executable.</summary>
public static class TitleMetadata
{
    public static string? ReadTitleId(Stream stream, string fileName)
    {
        if (!stream.CanSeek || stream.Length < 4)
        {
            return null;
        }

        stream.Position = 0;
        if (fileName.Equals("PARAM.SFO", StringComparison.OrdinalIgnoreCase))
        {
            return ReadSfoTitle(stream);
        }

        if (fileName.Equals("default.xex", StringComparison.OrdinalIgnoreCase))
        {
            return ReadXexTitle(stream);
        }

        return null;
    }

    public static string? PlatformFromTitleId(string titleId)
    {
        if (titleId.Length == 9 &&
            (titleId.StartsWith("BL", StringComparison.OrdinalIgnoreCase)
             || titleId.StartsWith("NP", StringComparison.OrdinalIgnoreCase)
             || titleId.StartsWith("BC", StringComparison.OrdinalIgnoreCase)))
        {
            return "ps3";
        }

        return null;
    }

    private static string? ReadSfoTitle(Stream stream)
    {
        var length = (int)Math.Min(stream.Length, 1024 * 1024);
        var data = new byte[length];
        stream.ReadExactly(data);
        if (data.Length < 20 || data[0] != 0x00 || data[1] != 0x50 || data[2] != 0x53 || data[3] != 0x46)
        {
            return null;
        }

        var keyStart = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        var dataStart = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(12));
        var count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16));
        if (count < 0 || count > 4096)
        {
            return null;
        }

        for (var i = 0; i < count; i++)
        {
            var entry = 20 + (i * 16);
            if (entry + 16 > data.Length)
            {
                break;
            }

            var keyOffset = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(entry));
            var dataLen = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 4));
            var dataOffset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 12));
            var keyPos = keyStart + keyOffset;
            var valuePos = dataStart + dataOffset;
            if (keyPos < 0 || valuePos < 0 || keyPos >= data.Length || valuePos >= data.Length || dataLen < 0)
            {
                continue;
            }

            var key = ReadCString(data, keyPos);
            if (!key.Equals("TITLE_ID", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var take = Math.Min(dataLen, data.Length - valuePos);
            return ReadCString(data, valuePos, take);
        }

        return null;
    }

    /// <summary>
    /// Reads the plaintext XEX2 execution-info title id. The optional header
    /// 0x00040006 points at the execution info; the title id is the fourth
    /// big-endian word. The executable body is not decrypted.
    /// </summary>
    private static string? ReadXexTitle(Stream stream)
    {
        var length = (int)Math.Min(stream.Length, 1024 * 1024);
        var data = new byte[length];
        stream.ReadExactly(data);
        if (data.Length < 24 || data[0] != (byte)'X' || data[1] != (byte)'E' || data[2] != (byte)'X' || data[3] != (byte)'2')
        {
            return null;
        }

        var count = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20));
        if (count <= 0 || count > 256 || 24 + (count * 8) > data.Length)
        {
            return null;
        }

        for (var i = 0; i < count; i++)
        {
            var id = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(24 + (i * 8)));
            var value = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(28 + (i * 8)));
            if (id != 0x00040006 || value < 0 || value + 16 > data.Length)
            {
                continue;
            }

            var title = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(value + 12));
            return title.ToString("X8");
        }

        return null;
    }

    private static string ReadCString(byte[] data, int start, int max = 128)
    {
        var end = start;
        var limit = Math.Min(data.Length, start + max);
        while (end < limit && data[end] != 0)
        {
            end++;
        }

        return Encoding.ASCII.GetString(data, start, Math.Max(0, end - start)).Trim();
    }
}
