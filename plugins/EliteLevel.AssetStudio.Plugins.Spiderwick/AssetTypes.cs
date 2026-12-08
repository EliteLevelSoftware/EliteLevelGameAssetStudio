using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Plugins.Spiderwick;

/// <summary>AWAD type hashes seen on the PS2 disc, with the magic each payload starts with.</summary>
internal static class AssetTypes
{
    public const uint Texture = 0x01F1096F;
    public const uint Prop = 0x00020752;
    public const uint Character = 0x0000BB12;
    public const uint Aniz = 0xFA5E717C;
    public const uint Adat = 0x44FE8920;
    public const uint Amap = 0x2A7E6F30;

    private static readonly Dictionary<uint, (string Extension, AssetKind Kind, string Label)> Known = new()
    {
        [Texture] = ("pb", AssetKind.Texture, "texture"),
        [Prop] = ("pspb", AssetKind.Model, "prop mesh"),
        [Character] = ("nm40", AssetKind.Model, "character mesh"),
        [Aniz] = ("aniz", AssetKind.Animation, "skeleton and animation set"),
        [Adat] = ("adat", AssetKind.Animation, "animation clip"),
        [Amap] = ("amap", AssetKind.Table, "name and link table"),
        [0x690BE5E8] = ("stri", AssetKind.Text, "string table"),
        [0xA117D668] = ("sttl", AssetKind.Text, "subtitles"),
        [0xB8D1C6C6] = ("txt", AssetKind.Text, "character script"),
        [0x00FA6F60] = ("txt", AssetKind.Text, "world path"),
        [0x0006D8A6] = ("sct", AssetKind.Raw, "script"),
        [0x194738A4] = ("navm", AssetKind.Raw, "navigation mesh"),
        [0x3072B942] = ("brxb", AssetKind.Raw, "brx"),
        [0xF9C2A901] = ("arps", AssetKind.Raw, "arps"),
        [0xE2F8E66E] = ("efp", AssetKind.Raw, "effects"),
        [0x009A2807] = ("pf", AssetKind.Raw, "font"),
        [0x06572A64] = ("play", AssetKind.Audio, "sound play list"),
        [0xBCBFB478] = ("tbl", AssetKind.Table, "table"),
        [0x5550C44A] = ("tbl", AssetKind.Table, "table"),
    };

    public static (string Extension, AssetKind Kind, string Label) Describe(uint type) =>
        Known.TryGetValue(type, out var known) ? known : ($"t{type:x8}", AssetKind.Raw, "unknown");
}
