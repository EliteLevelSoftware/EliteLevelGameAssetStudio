namespace EliteLevel.AssetStudio.Plugins.Eurocom;

/// <summary>
/// Layout switches that are properties of the game, not of the EDB version.
/// Ice Age 2 is also EDB v252 and keeps the older vertex and strip records.
/// </summary>
public sealed class GameProfile
{
    private GameProfile(string id, bool aweMesh, bool skipNeverDrawn, float colorScale, float inferredFps)
    {
        Id = id;
        AweMeshLayout = aweMesh;
        SkipNeverDrawnStrips = skipNeverDrawn;
        VertexColorScale = colorScale;
        InferredFramesPerSecond = inferredFps;
    }

    public string Id { get; }

    /// <summary>32-byte position/normal/uv vertices and 16-byte strips. Otherwise the older 24-byte vertex and 20-byte strip.</summary>
    public bool AweMeshLayout { get; }

    public bool SkipNeverDrawnStrips { get; }

    /// <summary>PC stage-0 colour is modulate-by-two on At World's End, so 0x80 is neutral. Applied to RGB only.</summary>
    public float VertexColorScale { get; }

    /// <summary>Not stored in the animation. 30 is a plausible playback rate for At World's End, marked inferred on every clip.</summary>
    public float InferredFramesPerSecond { get; }

    public static GameProfile Awe { get; } = new("awe-pc", true, true, 2f, 30f);

    public static GameProfile IceAge2 { get; } = new("ice-age-2", false, false, 1f, 30f);

    public static GameProfile FromExecutableName(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return Awe;
        }

        if (fileName.Contains("Ice Age 2", StringComparison.OrdinalIgnoreCase))
        {
            return IceAge2;
        }

        return Awe;
    }
}
