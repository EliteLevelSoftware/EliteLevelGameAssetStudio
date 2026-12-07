using System.Text;

namespace EliteLevel.AssetStudio.Plugins.Eurocom;

public sealed record SoundBankWave(uint Hash, uint SampleRate, uint SampleCount, uint Channels, uint Offset, uint Size, uint Field6, uint Field7);

public sealed record SoundBankSound(string Name, uint[] Elements);

public sealed class SoundBank
{
    public required SoundBankSound[] Sounds { get; init; }
    public required SoundBankWave[] Waves { get; init; }
    public required int AudioOffset { get; init; }
    public required int AudioSize { get; init; }
}

public static class EurocomAudio
{
    public readonly record struct MusxInfo(uint Hash, int Version, int Channels, int SampleRate, int DataSize, string Platform);

    public static MusxInfo ReadMusx(ReadOnlySpan<byte> data)
    {
        if (data.Length < 0x50 || data[0] != (byte)'M' || data[1] != (byte)'U' || data[2] != (byte)'S' || data[3] != (byte)'X')
        {
            throw new InvalidDataException("This is not a MUSX file.");
        }

        var bin = new Bin(data);
        var platform = data.Length >= 0x14 ? Encoding.ASCII.GetString(data.Slice(0x10, 4)) : "";
        var dataSize = 0;
        var channels = 0;
        var rate = 0;
        if (data.Length >= 0x50 && data[0x40] == (byte)'D' && data[0x41] == (byte)'A' && data[0x42] == (byte)'T' && data[0x43] == (byte)'4')
        {
            dataSize = (int)bin.U32(0x44);
            channels = (int)bin.U32(0x48);
            rate = (int)bin.U32(0x4C);
        }

        return new MusxInfo(bin.U32(4), (int)bin.U32(8), channels, rate, dataSize, platform);
    }

    public static SoundBank ReadBank(ReadOnlySpan<byte> data)
    {
        var start = IndexOf(data, "FORM"u8);
        if (start < 0 || start + 12 > data.Length)
        {
            throw new InvalidDataException("This file has no SBNK form.");
        }

        var form = Encoding.ASCII.GetString(data.Slice(start + 8, 4));
        if (form != "SBNK")
        {
            throw new InvalidDataException("The IFF form is not SBNK.");
        }

        var sounds = new List<SoundBankSound>();
        var waves = new List<SoundBankWave>();
        var audioOffset = 0;
        var audioSize = 0;
        var cursor = start + 12;
        var end = Math.Min(data.Length, start + 8 + (int)new Bin(data).U32(start + 4));
        while (cursor + 8 <= end)
        {
            if (data[cursor] == 0xAB && data[cursor + 1] == 0xAB && data[cursor + 2] == 0xAB && data[cursor + 3] == 0xAB)
            {
                cursor += 4;
                continue;
            }

            var tag = Encoding.ASCII.GetString(data.Slice(cursor, 4));
            var size = (int)new Bin(data).U32(cursor + 4);
            var payload = cursor + 8;
            if (size < 0 || payload + size > data.Length)
            {
                break;
            }

            if (tag == "FORM")
            {
                var inner = Encoding.ASCII.GetString(data.Slice(payload, 4));
                if (inner == "PARA")
                {
                    sounds.Add(ReadParagraph(data.Slice(payload + 4, size - 4)));
                }
            }
            else if (tag == "WAV_" && size >= 32)
            {
                var bin = new Bin(data.Slice(payload, size));
                waves.Add(new SoundBankWave(bin.U32(0), bin.U32(4), bin.U32(8), bin.U32(12), bin.U32(16), bin.U32(20), bin.U32(24), bin.U32(28)));
            }
            else if (tag == "AUDD")
            {
                audioOffset = payload;
                audioSize = size;
            }

            cursor = payload + size + ((4 - (size & 3)) & 3);
        }

        return new SoundBank { Sounds = sounds.ToArray(), Waves = waves.ToArray(), AudioOffset = audioOffset, AudioSize = audioSize };
    }

    private static SoundBankSound ReadParagraph(ReadOnlySpan<byte> data)
    {
        var name = "";
        var elements = new List<uint>();
        var cursor = 0;
        while (cursor + 8 <= data.Length)
        {
            var tag = Encoding.ASCII.GetString(data.Slice(cursor, 4));
            var size = (int)new Bin(data).U32(cursor + 4);
            var payload = cursor + 8;
            if (size < 0 || payload + size > data.Length)
            {
                break;
            }

            if (tag == "NAME")
            {
                var text = data.Slice(payload, size);
                var zero = text.IndexOf((byte)0);
                name = Encoding.ASCII.GetString(zero >= 0 ? text[..zero] : text);
            }
            else if (tag == "ELMT" && size >= 4)
            {
                elements.Add(new Bin(data).U32(payload));
            }

            cursor = payload + size + ((4 - (size & 3)) & 3);
        }

        return new SoundBankSound(name, elements.ToArray());
    }

    private static int IndexOf(ReadOnlySpan<byte> data, ReadOnlySpan<byte> needle)
    {
        for (var i = 0; i + needle.Length <= data.Length; i++)
        {
            if (data.Slice(i, needle.Length).SequenceEqual(needle))
            {
                return i;
            }
        }

        return -1;
    }
}

public static class EurocomVideo
{
    public readonly record struct Frame(int Offset, int Length);

    public sealed record Movie(int Frames, int Width, int Height, uint Unknown, Frame[] JpegFrames);

    public static Movie ReadMjp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 16)
        {
            throw new InvalidDataException("An MJP header is 16 bytes.");
        }

        var bin = new Bin(data);
        var declared = (int)bin.U32(0);
        var frames = new List<Frame>();
        var cursor = 16;
        while (cursor + 3 < data.Length)
        {
            if (data[cursor] != 0xFF || data[cursor + 1] != 0xD8 || data[cursor + 2] != 0xFF)
            {
                break;
            }

            var end = cursor + 2;
            var found = false;
            while (end + 1 < data.Length)
            {
                if (data[end] == 0xFF && data[end + 1] == 0xD9)
                {
                    end += 2;
                    found = true;
                    break;
                }

                end++;
            }

            if (!found)
            {
                break;
            }

            frames.Add(new Frame(cursor, end - cursor));
            cursor = end;
        }

        if (declared != frames.Count)
        {
            throw new InvalidDataException($"MJP header says {declared} frames and {frames.Count} JPEG frames were found.");
        }

        return new Movie(declared, (int)bin.U32(4), (int)bin.U32(8), bin.U32(12), frames.ToArray());
    }
}
