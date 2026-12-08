using System.Buffers.Binary;
using System.IO.Compression;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>
/// The 12-byte zlib wrappers: "SFZC" on .ZWD archives and "ZLIB" on .PSW worlds.
/// Magic, compressed size, uncompressed size, then a zlib stream.
/// </summary>
internal static class ZlibWrapper
{
    public const int HeaderSize = 12;

    public static bool IsWrapped(ReadOnlySpan<byte> header) =>
        header.Length >= HeaderSize && (header[..4].SequenceEqual("SFZC"u8) || header[..4].SequenceEqual("ZLIB"u8));

    public static (int Compressed, int Uncompressed) ReadSizes(ReadOnlySpan<byte> header)
    {
        if (!IsWrapped(header))
        {
            throw new InvalidDataException("Not an SFZC or ZLIB wrapped file.");
        }

        var compressed = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        var uncompressed = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        if (compressed < 0 || uncompressed < 0 || uncompressed > 512 * 1024 * 1024)
        {
            throw new InvalidDataException("The wrapper sizes are out of range.");
        }

        return (compressed, uncompressed);
    }

    /// <summary>Inflates the whole payload.</summary>
    public static byte[] Inflate(Stream stream)
    {
        var header = new byte[HeaderSize];
        stream.ReadExactly(header);
        var (_, uncompressed) = ReadSizes(header);
        var output = new byte[uncompressed];
        using var zlib = new ZLibStream(stream, CompressionMode.Decompress, leaveOpen: true);
        var read = 0;
        while (read < output.Length)
        {
            var got = zlib.Read(output, read, output.Length - read);
            if (got == 0)
            {
                throw new InvalidDataException($"The zlib stream ended after {read} of {uncompressed} bytes.");
            }

            read += got;
        }

        return output;
    }

    /// <summary>Inflates only the first <paramref name="count"/> bytes, enough for a table of contents.</summary>
    public static byte[] InflatePrefix(Stream stream, int count, out int uncompressed)
    {
        var header = new byte[HeaderSize];
        stream.ReadExactly(header);
        (_, uncompressed) = ReadSizes(header);
        count = Math.Min(count, uncompressed);
        var output = new byte[count];
        using var zlib = new ZLibStream(stream, CompressionMode.Decompress, leaveOpen: true);
        zlib.ReadExactly(output);
        return output;
    }

    /// <summary>Wraps bytes the way the game does. Used by tests to build fixtures.</summary>
    public static byte[] Wrap(ReadOnlySpan<byte> payload, string magic)
    {
        using var body = new MemoryStream();
        using (var zlib = new ZLibStream(body, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(payload);
        }

        var compressed = body.ToArray();
        var output = new byte[HeaderSize + compressed.Length];
        System.Text.Encoding.ASCII.GetBytes(magic, output);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), compressed.Length);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(8), payload.Length);
        compressed.CopyTo(output, HeaderSize);
        return output;
    }
}
