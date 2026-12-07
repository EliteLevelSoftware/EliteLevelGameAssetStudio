using System.Text;
using System.Text.Json;
using EliteLevel.AssetStudio.Cli;
using EliteLevel.AssetStudio.Core.Tests;

namespace EliteLevel.AssetStudio.Cli.Tests;

public class CliTests
{
    public CliTests()
    {
        Environment.SetEnvironmentVariable("EGAS_SETTINGS", Path.Combine(Path.GetTempPath(), "egas-cli-settings.json"));
    }

    [Fact]
    public void Missing_game_file_exits_2_and_names_it()
    {
        var stderr = new StringWriter();
        var missing = Path.Combine(Temp(), "Absent Game.iso");
        Assert.Equal(2, CliHost.Run(["detect", missing], new StringWriter(), stderr));
        Assert.Contains("Absent Game.iso", stderr.ToString());
    }

    [Fact]
    public async Task Missing_keys_file_exits_3_with_a_clear_message()
    {
        var root = Temp();
        var cpk = Path.Combine(root, "Loose.cpk");
        await File.WriteAllBytesAsync(cpk, SyntheticArchives.Cpk([("Pack\\Note.txt", new byte[] { 1 })], 7, true));
        var stderr = new StringWriter();
        var keys = Path.Combine(root, "nowhere", "prod.keys");
        Assert.Equal(3, CliHost.Run(["detect", cpk, "--keys", keys], new StringWriter(), stderr));
        Assert.Contains(keys, stderr.ToString());
        Assert.Contains("--keys", stderr.ToString());
    }

    [Fact]
    public void Keys_option_without_a_path_is_a_usage_error()
    {
        var stderr = new StringWriter();
        Assert.Equal(1, CliHost.Run(["detect", "anything", "--keys"], new StringWriter(), stderr));
        Assert.Contains("--keys needs", stderr.ToString());
    }

    [Fact]
    public async Task Detect_list_export_and_hash_a_synthetic_archive()
    {
        var root = Temp();
        var payload = Encoding.ASCII.GetBytes("cli-bytes");
        var cpk = Path.Combine(root, "Loose.cpk");
        await File.WriteAllBytesAsync(cpk, SyntheticArchives.Cpk([("Pack\\Note.txt", payload)], 7, true));
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var detect = CliHost.Run(["detect", cpk, "--json"], stdout, stderr);
        Assert.Equal(0, detect);
        using var json = JsonDocument.Parse(stdout.ToString());
        Assert.Equal("elitelevel.diablo3", json.RootElement.GetProperty("plugin").GetProperty("id").GetString());
        Assert.Equal("Diablo III", json.RootElement.GetProperty("game").GetString());

        stdout = new StringWriter();
        Assert.Equal(0, CliHost.Run(["list", cpk, "--kind", "raw", "--json"], stdout, stderr));
        using var list = JsonDocument.Parse(stdout.ToString());
        Assert.Contains(list.RootElement.EnumerateArray(), item => item.GetProperty("name").GetString() == "Note.txt");

        var exported = Path.Combine(root, "out");
        stdout = new StringWriter();
        Assert.Equal(0, CliHost.Run(["export", cpk, "--out", exported, "--format", "raw", "--pattern", "*.txt"], stdout, stderr));
        Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(exported, "Loose.cpk", "Pack", "Note.txt")));

        stdout = new StringWriter();
        Assert.Equal(0, CliHost.Run(["hash", cpk, "--json"], stdout, stderr));
        using var hash = JsonDocument.Parse(stdout.ToString());
        Assert.Equal(64, hash.RootElement.GetProperty("entries")[0].GetProperty("sha256").GetString()!.Length);

        stdout = new StringWriter();
        Assert.Equal(0, CliHost.Run(["info", cpk], stdout, stderr));
        Assert.Contains("Diablo III", stdout.ToString());

        stdout = new StringWriter();
        Assert.Equal(1, CliHost.Run(["d3", "powers", cpk], stdout, stderr));
        Assert.Contains("not in version 0.1", stderr.ToString());
    }

    [Fact]
    public async Task No_match_exits_4_and_toc_round_trips()
    {
        var root = Temp();
        var note = Path.Combine(root, "note.txt");
        await File.WriteAllTextAsync(note, "hello");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Assert.Equal(4, CliHost.Run(["detect", root, "--json"], stdout, stderr));
        Assert.Equal(4, CliHost.Run(["list", root], new StringWriter(), new StringWriter()));
        Assert.Equal(4, CliHost.Run(["hash", note], new StringWriter(), new StringWriter()));

        var toc = Path.Combine(root, "CoreTOC.dat");
        await File.WriteAllBytesAsync(toc, SyntheticArchives.SegmentedToc(true, [(29, 5, "Power5")]));
        stdout = new StringWriter();
        stderr = new StringWriter();
        Assert.Equal(0, CliHost.Run(["d3", "toc", toc, "--json"], stdout, stderr));
        using var parsed = JsonDocument.Parse(stdout.ToString());
        Assert.Equal("big", parsed.RootElement[0].GetProperty("endian").GetString());
        Assert.Equal("Power5", parsed.RootElement[0].GetProperty("entries")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void Unknown_command_is_usage()
    {
        var stderr = new StringWriter();
        Assert.Equal(1, CliHost.Run(["nope"], new StringWriter(), stderr));
        Assert.Contains("Unknown command", stderr.ToString());
    }

    private static string Temp()
    {
        var path = Path.Combine(Path.GetTempPath(), "egas-cli", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
