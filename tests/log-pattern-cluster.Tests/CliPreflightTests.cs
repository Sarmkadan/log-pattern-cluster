// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster.Tests;

public sealed class CliPreflightTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("logclust-preflight-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string WriteLog(string name, IEnumerable<string> lines)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllLines(path, lines);
        return path;
    }

    private static async Task<(int Code, string Out, string Err)> Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await new Commands(stdout, stderr).RunAsync(args);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private string MixedJsonLog() => WriteLog("mixed.jsonl", ["{\"msg\":\"a b\"}", "{\"other\":1}", "not json"]);

    [Fact]
    public async Task Top_InvalidDepthIsUsageError()
    {
        var log = WriteLog("app.log", SyntheticCorpus.Errors(10));
        var (code, _, err) = await Run("top", log, "--depth", "2");

        Assert.Equal(2, code);
        Assert.DoesNotContain("Parameter", err, StringComparison.Ordinal);
        Assert.Contains("--depth must be at least 3.", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Top_InvalidSimIsUsageError()
    {
        var log = WriteLog("app.log", SyntheticCorpus.Errors(10));
        var (code, _, err) = await Run("top", log, "--sim", "1.5");

        Assert.Equal(2, code);
        Assert.Contains("--sim must be within 0..1.", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Top_UnknownFormatIsUsageError()
    {
        var log = WriteLog("app.log", SyntheticCorpus.Errors(10));
        var (code, _, err) = await Run("top", log, "-f", "xml");

        Assert.Equal(2, code);
        Assert.Contains("Unknown log format 'xml'", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Top_WarnsAboutRecordsWithoutField()
    {
        var (code, _, err) = await Run("top", MixedJsonLog(), "-f", "json", "--field", "msg");

        Assert.Equal(0, code);
        Assert.Contains("warning: 2 of 3", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Top_NoWarningWhenAllRecordsHaveField()
    {
        var log = WriteLog("ok.jsonl", ["{\"msg\":\"a b\"}", "{\"msg\":\"a c\"}"]);
        var (code, _, err) = await Run("top", log, "-f", "json", "--field", "msg");

        Assert.Equal(0, code);
        Assert.Empty(err);
    }

    [Fact]
    public async Task Top_UnknownOptionIsReportedBeforeReading()
    {
        var (code, _, err) = await Run("top", MixedJsonLog(), "-f", "json", "--field", "msg", "--bogus", "1");

        Assert.Equal(2, code);
        Assert.Contains("Unknown option", err, StringComparison.Ordinal);
        Assert.DoesNotContain("warning:", err, StringComparison.Ordinal);
    }
}
