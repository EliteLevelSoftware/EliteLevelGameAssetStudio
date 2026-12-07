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
// C# port by Elite Level Software of coretoc_parser.py from D3CPKUnpack.
// Includes the elitelevel big-endian segmented TOC detection (segmented_endian / segmented_header).

using System.Buffers.Binary;
using System.Text;

namespace EliteLevel.AssetStudio.Plugins.Diablo3;

public sealed record TocEntry(int GroupId, int SnoId, string Name, string GroupName, string Extension);

public static class CoreToc
{
    public const int SegmentedHeader = 844;
    public const int SegmentedGroups = 70;

    private static readonly Dictionary<int, (string Name, string Extension)> Groups = new()
    {
        [1] = ("Actor", "acr"),
        [2] = ("Adventure", "adv"),
        [3] = ("AiBehavior", "aib"),
        [4] = ("AiState", "ais"),
        [5] = ("AmbientSound", "ams"),
        [6] = ("Anim", "ani"),
        [7] = ("Anim2D", "an2"),
        [8] = ("AnimSet", "ans"),
        [9] = ("Appearance", "app"),
        [11] = ("Cloth", "clt"),
        [12] = ("Conversation", "cnv"),
        [13] = ("ConversationList", "cnl"),
        [14] = ("EffectGroup", "efg"),
        [15] = ("Encounter", "enc"),
        [17] = ("Explosion", "xpl"),
        [18] = ("FlagSet", "flg"),
        [19] = ("Font", "fnt"),
        [20] = ("GameBalance", "gam"),
        [21] = ("Globals", "glo"),
        [22] = ("LevelArea", "lvl"),
        [23] = ("Light", "lit"),
        [24] = ("MarkerSet", "mrk"),
        [25] = ("Monster", "mon"),
        [26] = ("Observer", "obs"),
        [27] = ("Particle", "prt"),
        [28] = ("Physics", "phy"),
        [29] = ("Power", "pow"),
        [31] = ("Quest", "qst"),
        [32] = ("Rope", "rop"),
        [33] = ("Scene", "scn"),
        [34] = ("SceneGroup", "scg"),
        [35] = ("Script", "scr"),
        [36] = ("ShaderMap", "shm"),
        [37] = ("Shaders", "shd"),
        [38] = ("Shakes", "shk"),
        [39] = ("SkillKit", "skl"),
        [40] = ("Sound", "snd"),
        [41] = ("SoundBank", "sbk"),
        [42] = ("StringList", "stl"),
        [43] = ("Surface", "srf"),
        [44] = ("Textures", "tex"),
        [45] = ("Trail", "trl"),
        [46] = ("UI", "ui"),
        [47] = ("Weather", "wth"),
        [48] = ("Worlds", "wrl"),
        [49] = ("Recipe", "rcp"),
        [51] = ("Condition", "cnd"),
        [52] = ("TreasureClass", "trs"),
        [54] = ("Conductor", "con"),
        [55] = ("TimedEvent", "tme"),
        [56] = ("Act", "act"),
        [57] = ("Material", "mat"),
        [58] = ("QuestRange", "qsr"),
        [59] = ("Lore", "lor"),
        [60] = ("Reverb", "rev"),
        [61] = ("PhysMesh", "phm"),
        [62] = ("Music", "mus"),
        [63] = ("Tutorial", "tut"),
        [64] = ("BossEncounter", "bos"),
        [65] = ("ControlScheme", "ctr"),
        [66] = ("Accolade", "aco"),
        [67] = ("AnimTree", "ant"),
        [68] = ("Vibrations", "vib"),
        [69] = ("DungeonFinder", "dfn")
    };

    public static IReadOnlyList<TocEntry> Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            throw new InvalidDataException("CoreTOC is too small.");
        }

        var count = BinaryPrimitives.ReadInt32BigEndian(data);
        var expected = 4L + (count * 136L);
        if (count >= 0 && expected == data.Length)
        {
            return ParseFlat(data, count);
        }

        if (data.Length >= SegmentedHeader)
        {
            return ParseSegmented(data);
        }

        throw new InvalidDataException("This file does not look like a console CoreTOC.dat.");
    }

    /// <summary>elitelevel: pick the byte order whose counts and offsets fit the file.</summary>
    public static bool TrySegmentedEndian(ReadOnlySpan<byte> data, out bool bigEndian)
    {
        bigEndian = false;
        if (data.Length < SegmentedHeader)
        {
            return false;
        }

        foreach (var big in new[] { false, true })
        {
            if (SegmentedFits(data, big))
            {
                bigEndian = big;
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<TocEntry> ParseFlat(ReadOnlySpan<byte> data, int count)
    {
        var entries = new List<TocEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = 4 + (i * 136);
            var group = BinaryPrimitives.ReadInt32BigEndian(data[offset..]);
            var sno = BinaryPrimitives.ReadInt32BigEndian(data[(offset + 4)..]);
            var name = CString(data.Slice(offset + 8, 128));
            entries.Add(Make(group, sno, name));
        }

        return entries;
    }

    private static IReadOnlyList<TocEntry> ParseSegmented(ReadOnlySpan<byte> data)
    {
        if (!TrySegmentedEndian(data, out var big))
        {
            big = false;
        }

        var counts = ReadInts(data, 0, SegmentedGroups, big);
        var offsets = ReadInts(data, SegmentedGroups * 4, SegmentedGroups, big);
        var entries = new List<TocEntry>();
        for (var group = 0; group < SegmentedGroups; group++)
        {
            if (counts[group] <= 0)
            {
                continue;
            }

            var baseOffset = SegmentedHeader + offsets[group];
            var names = baseOffset + (counts[group] * 12);
            if (names > data.Length)
            {
                throw new InvalidDataException($"TOC group table at {baseOffset} runs past the end of the file.");
            }

            for (var row = 0; row < counts[group]; row++)
            {
                var at = baseOffset + (row * 12);
                var gid = ReadInt(data, at, big);
                var sid = ReadInt(data, at + 4, big);
                var nameOff = ReadInt(data, at + 8, big);
                var start = names + nameOff;
                if (start < names || start >= data.Length)
                {
                    throw new InvalidDataException($"Bad TOC name offset {nameOff}.");
                }

                entries.Add(Make(gid, sid, CString(data[start..])));
            }
        }

        return entries;
    }

    private static bool SegmentedFits(ReadOnlySpan<byte> data, bool big)
    {
        var counts = ReadInts(data, 0, SegmentedGroups, big);
        var offsets = ReadInts(data, SegmentedGroups * 4, SegmentedGroups, big);
        var max = 0;
        foreach (var value in counts.Concat(offsets))
        {
            if (value < 0 || value >= data.Length)
            {
                return false;
            }

            if (value > max)
            {
                max = value;
            }
        }

        return SegmentedHeader + max <= data.Length;
    }

    private static int[] ReadInts(ReadOnlySpan<byte> data, int offset, int count, bool big)
    {
        var values = new int[count];
        for (var i = 0; i < count; i++)
        {
            values[i] = ReadInt(data, offset + (i * 4), big);
        }

        return values;
    }

    private static int ReadInt(ReadOnlySpan<byte> data, int offset, bool big) =>
        big
            ? BinaryPrimitives.ReadInt32BigEndian(data[offset..])
            : BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

    private static TocEntry Make(int group, int sno, string name)
    {
        var known = Groups.TryGetValue(group, out var info) ? info : ($"Unknown{group}", $"g{group:00}");
        return new TocEntry(group, sno, name, known.Item1, known.Item2);
    }

    private static string CString(ReadOnlySpan<byte> data)
    {
        var end = data.IndexOf((byte)0);
        if (end < 0)
        {
            end = data.Length;
        }

        return Encoding.Latin1.GetString(data[..end]);
    }
}
