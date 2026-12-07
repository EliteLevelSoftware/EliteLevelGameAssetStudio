namespace EliteLevel.AssetStudio.Plugins.Eurocom;

public sealed record FileListEntry(
    string Path,
    uint Hash,
    uint Length,
    uint Version,
    uint Flags,
    uint Offset,
    uint DataFile,
    int LocationCount);

public sealed class FileList
{
    private FileList(int version, ushort buildType, ushort lastDataFile, IReadOnlyList<FileListEntry> files)
    {
        Version = version;
        BuildType = buildType;
        LastDataFile = lastDataFile;
        Files = files;
    }

    public int Version { get; }

    /// <summary>Stored as in the header. Its meaning is not known.</summary>
    public ushort BuildType { get; }

    /// <summary>Last data-file index, not a count. One .000 file is 0.</summary>
    public ushort LastDataFile { get; }

    public IReadOnlyList<FileListEntry> Files { get; }

    public static bool LooksLike(ReadOnlySpan<byte> data)
    {
        if (data.Length < 0x14)
        {
            return false;
        }

        try
        {
            var bin = Bin.Detect(data);
            var version = bin.U32(0);
            return version is 5 or 6 or 7 or 9 or 10;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    public static FileList Read(ReadOnlySpan<byte> data)
    {
        var bin = Bin.Detect(data);
        var version = (int)bin.U32(0);
        if (version is < 5 or > 10 or 8)
        {
            throw new InvalidDataException($"Filelist version {version} is not 5-7 or 9-10.");
        }

        var fileSize = (int)bin.U32(4);
        if (fileSize <= 0 || fileSize > data.Length)
        {
            throw new InvalidDataException("Filelist size does not match the buffer.");
        }

        var count = bin.I32(8);
        if (count < 0 || count > 1_000_000)
        {
            throw new InvalidDataException("Filelist count is not usable.");
        }

        var buildType = bin.U16(12);
        var lastData = bin.U16(14);
        var nameOffset = 0x10 + (int)bin.U32(16);
        var cursor = 0x14;
        var pending = new List<(uint Length, uint Hash, uint Version, uint Flags, uint Offset, uint DataFile, int Locations)>(count);
        for (var i = 0; i < count; i++)
        {
            if (version <= 7)
            {
                var length = bin.U32(cursor);
                var hash = bin.U32(cursor + 4);
                var fileVersion = bin.U32(cursor + 8);
                var flags = bin.U32(cursor + 12);
                var locations = (int)bin.U32(cursor + 16);
                cursor += 20;
                if (locations < 1 || locations > 64)
                {
                    throw new InvalidDataException($"File {i} has {locations} locations.");
                }

                var offset = bin.U32(cursor);
                var dataFile = bin.U32(cursor + 4);
                cursor += 8 * locations;
                pending.Add((length, hash, fileVersion, flags, offset, dataFile, locations));
            }
            else
            {
                cursor += 4;
                var hash = bin.U32(cursor);
                var fileVersion = bin.U32(cursor + 4);
                var flags = bin.U32(cursor + 8);
                var length = bin.U32(cursor + 12);
                var locations = (int)bin.U32(cursor + 16);
                cursor += 20;
                if (locations < 1 || locations > 64)
                {
                    throw new InvalidDataException($"File {i} has {locations} locations.");
                }

                cursor += 4;
                var offset = bin.U32(cursor);
                var dataFile = bin.U32(cursor + 4);
                cursor += 8;
                cursor += 12 * (locations - 1);
                pending.Add((length, hash, fileVersion, flags, offset, dataFile, locations));
            }
        }

        if (nameOffset < 0 || nameOffset > fileSize)
        {
            throw new InvalidDataException("Filelist name table is outside the index.");
        }

        var slots = new long[count];
        for (var i = 0; i < count; i++)
        {
            var slot = nameOffset + 4 * i;
            slots[i] = (uint)bin.U32(slot) + slot;
        }

        var order = Enumerable.Range(0, count).OrderBy(index => slots[index]).ToArray();
        var names = new string[count];
        for (var rank = 0; rank < count; rank++)
        {
            var index = order[rank];
            var start = (int)slots[index];
            var end = rank + 1 < count ? (int)slots[order[rank + 1]] : fileSize;
            if (start < 0 || end < start || end > data.Length)
            {
                throw new InvalidDataException("A filelist name is outside the index.");
            }

            names[index] = Names.DecodeName(data.Slice(start, end - start), rank, version);
        }

        var files = new List<FileListEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var item = pending[i];
            files.Add(new FileListEntry(names[i], item.Hash, item.Length, item.Version, item.Flags, item.Offset, item.DataFile, item.Locations));
        }

        return new FileList(version, buildType, lastData, files);
    }
}
