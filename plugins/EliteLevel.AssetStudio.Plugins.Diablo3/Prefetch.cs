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
// C# port by Elite Level Software of prefetch_parser.py from D3CPKUnpack.
// Byte order is detected the same way: the endian whose declared size matches the file.

using System.Buffers.Binary;

namespace EliteLevel.AssetStudio.Plugins.Diablo3;

public sealed record PrefetchDep(int GroupId, int SnoId);

public sealed record PrefetchParent(int GroupId, int SnoId, int DepCount, int FirstDep, IReadOnlyList<PrefetchDep> Deps);

public sealed record PrefetchFile(bool BigEndian, IReadOnlyList<PrefetchParent> Parents);

public static class Prefetch
{
    public static PrefetchFile Parse(ReadOnlySpan<byte> data)
    {
        foreach (var big in new[] { true, false })
        {
            if (Fits(data, big, out var count, out var total, out var depsAt))
            {
                return Read(data, big, count, total, depsAt);
            }
        }

        throw new InvalidDataException("Size does not fit a Prefetch.dat in either byte order.");
    }

    private static bool Fits(ReadOnlySpan<byte> data, bool big, out int count, out int total, out int depsAt)
    {
        count = 0;
        total = 0;
        depsAt = 0;
        if (data.Length < 4)
        {
            return false;
        }

        count = ReadU32(data, 0, big);
        if (count < 0)
        {
            return false;
        }

        var depsPos = 4L + (count * 16L) + 4;
        if (depsPos > data.Length)
        {
            return false;
        }

        total = ReadU32(data, (int)depsPos - 4, big);
        if (total < 0)
        {
            return false;
        }

        if (depsPos + (total * 8L) != data.Length)
        {
            return false;
        }

        depsAt = (int)depsPos;
        return true;
    }

    private static PrefetchFile Read(ReadOnlySpan<byte> data, bool big, int count, int total, int depsAt)
    {
        var parents = new List<(int Group, int Sno, int Deps, int First)>(count);
        for (var i = 0; i < count; i++)
        {
            var at = 4 + (i * 16);
            parents.Add((
                ReadU32(data, at, big),
                ReadU32(data, at + 4, big),
                ReadU32(data, at + 8, big),
                ReadU32(data, at + 12, big)));
        }

        var flat = new List<PrefetchDep>(total);
        for (var i = 0; i < total; i++)
        {
            var at = depsAt + (i * 8);
            flat.Add(new PrefetchDep(ReadU32(data, at, big), ReadU32(data, at + 4, big)));
        }

        var declared = parents.Sum(parent => parent.Deps);
        if (declared != total)
        {
            throw new InvalidDataException($"Dependency count mismatch: parents declare {declared}, the list has {total}.");
        }

        var position = 0;
        foreach (var parent in parents.OrderBy(parent => parent.First))
        {
            if (parent.Deps == 0)
            {
                continue;
            }

            if (parent.First != position)
            {
                throw new InvalidDataException($"Dependency ranges do not partition the list at {position}.");
            }

            position += parent.Deps;
        }

        var graph = parents.Select(parent => new PrefetchParent(
            parent.Group,
            parent.Sno,
            parent.Deps,
            parent.First,
            parent.Deps == 0 ? [] : flat.Skip(parent.First).Take(parent.Deps).ToArray())).ToArray();
        return new PrefetchFile(big, graph);
    }

    private static int ReadU32(ReadOnlySpan<byte> data, int offset, bool big)
    {
        var value = big
            ? BinaryPrimitives.ReadUInt32BigEndian(data[offset..])
            : BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        return value > int.MaxValue ? -1 : (int)value;
    }
}
