namespace EliteLevel.AssetStudio.Geometry;

/// <summary>Address maps from a texel block (x, y) to its position in console texture memory.</summary>
public static class TextureSwizzle
{
    /// <summary>
    /// Xbox 360 tiled layout (XGAddress2DTiledOffset). Width is in blocks and padded to 32;
    /// bytesPerBlock is 4, 8 or 16. Returns a block index.
    /// </summary>
    public static int Xbox360(int x, int y, int widthInBlocks, int bytesPerBlock)
    {
        var alignedWidth = (widthInBlocks + 31) & ~31;
        var logBpp = (bytesPerBlock >> 2) + ((bytesPerBlock >> 1) >> (bytesPerBlock >> 2));
        var macro = ((x >> 5) + ((y >> 5) * (alignedWidth >> 5))) << (logBpp + 7);
        var micro = ((x & 7) + ((y & 6) << 2)) << logBpp;
        var offset = macro + ((micro & ~15) << 1) + (micro & 15) + ((y & 8) << (3 + logBpp)) + ((y & 1) << 4);
        return ((((offset & ~511) << 3) + ((offset & 448) << 2) + (offset & 63)
            + ((y & 16) << 7) + (((((y & 8) >> 2) + (x >> 3)) & 3) << 6)) >> logBpp);
    }

    /// <summary>Number of 8-row GOBs per block for the Tegra block-linear layout of an image this many blocks high.</summary>
    public static int TegraBlockHeight(int heightInBlocks)
    {
        var blockHeight = 16;
        while (blockHeight > 1 && heightInBlocks <= (blockHeight / 2) * 8)
        {
            blockHeight /= 2;
        }

        return blockHeight;
    }

    /// <summary>Switch (Tegra X1) block-linear layout. Returns a byte offset.</summary>
    public static int Tegra(int x, int y, int widthInBlocks, int bytesPerBlock, int blockHeight)
    {
        var widthInGobs = ((widthInBlocks * bytesPerBlock) + 63) / 64;
        var xBytes = x * bytesPerBlock;
        var gob = ((y / (8 * blockHeight)) * 512 * blockHeight * widthInGobs)
            + ((xBytes / 64) * 512 * blockHeight)
            + (((y % (8 * blockHeight)) / 8) * 512);
        return gob + (((xBytes % 64) / 32) * 256) + (((y % 8) / 2) * 64) + (((xBytes % 32) / 16) * 32) + ((y % 2) * 16) + (xBytes % 16);
    }
}
