namespace EliteLevel.AssetStudio.Plugins.Diablo3;

/// <summary>The console build a CPK came from. It decides texture tiling.</summary>
public enum ConsolePlatform
{
    Unknown = 0,
    Xbox360,
    PS3,
    Switch
}

public static class ConsolePlatforms
{
    /// <summary>PS3 ships CPK version 6, Xbox 360 version 7 big-endian, Switch version 7 little-endian.</summary>
    public static ConsolePlatform FromCpk(CpkHeader header) => header switch
    {
        { BigEndian: true, Version: 6 } => ConsolePlatform.PS3,
        { BigEndian: true, Version: 7 } => ConsolePlatform.Xbox360,
        { BigEndian: false } => ConsolePlatform.Switch,
        _ => ConsolePlatform.Unknown
    };

    public static string Tag(ConsolePlatform platform) => platform switch
    {
        ConsolePlatform.Xbox360 => "xbox360",
        ConsolePlatform.PS3 => "ps3",
        ConsolePlatform.Switch => "switch",
        _ => "unknown"
    };
}
