using System.Security.Cryptography;
using System.Text.Json;
using EliteLevel.AssetStudio.PluginApi;

namespace EliteLevel.AssetStudio.Core;

public sealed record ExportResult(int Written, int Skipped, int ProtectedSkipped, long Bytes);

public static class RawExport
{
    public static async Task<ExportResult> WriteAsync(
        IAssetSource source,
        IEnumerable<AssetEntry> entries,
        string destination,
        bool skipExisting,
        bool includeProtected,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destination);
        var root = Path.GetFullPath(destination);
        var written = 0;
        var skipped = 0;
        var protectedSkipped = 0;
        long bytes = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!includeProtected && entry.Tags.Any(tag => tag.Equals("protected", StringComparison.OrdinalIgnoreCase)))
            {
                protectedSkipped++;
                continue;
            }

            if (VirtualPath.IsUnsafe(entry.Path))
            {
                throw new IOException($"The asset path is not safe to write: {entry.Path}");
            }

            var relative = VirtualPath.Normalize(entry.Path).Replace('/', Path.DirectorySeparatorChar);
            foreach (var bad in new[] { '<', '>', ':', '"', '?', '*', '|' })
            {
                relative = relative.Replace(bad, '_');
            }

            var target = Path.GetFullPath(Path.Combine(root, relative));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && !target.Equals(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"Refusing to write outside the destination: {entry.Path}");
            }

            if (skipExisting && File.Exists(target))
            {
                skipped++;
                continue;
            }

            var folder = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            await using var input = await source.OpenRawAsync(entry, cancellationToken).ConfigureAwait(false);
            await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            written++;
            bytes += output.Length;
        }

        return new ExportResult(written, skipped, protectedSkipped, bytes);
    }
}

public static class ContentHash
{
    public static async Task<string> Sha256Async(Stream stream, CancellationToken cancellationToken)
    {
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string Sha256(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}

public static class StudioJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };
}
