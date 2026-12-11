// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Text.Json;

namespace LogPatternCluster.Tests;

public sealed class CliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("logclust-tests-").FullName;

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

    [Fact]
    public async Task MineThenDiff_JsonSnapshotsReportNewAndSpiking()
    {
        var before = WriteLog("before.log", SyntheticCorpus.Login(400).Concat(SyntheticCorpus.CacheMiss(10)));
        var after = WriteLog("after.log", SyntheticCorpus.Login(400, 9).Concat(SyntheticCorpus.CacheMiss(100)).Concat(SyntheticCorpus.Errors(5)));
        var a = Path.Combine(_dir, "before.json");
        var b = Path.Combine(_dir, "after.json");

        Assert.Equal(0, (await Run("mine", before, "-o", a)).Code);
        Assert.Equal(0, (await Run("mine", after, "-o", b)).Code);
        var (code, output, _) = await Run("diff", a, b, "--min-ratio", "3");

        Assert.Equal(0, code);
        Assert.Contains("NEW (1)", output, StringComparison.Ordinal);
        Assert.Contains("ERROR payment gateway timeout after <NUM> retries", output, StringComparison.Ordinal);
        Assert.Contains("SPIKING (1)", output, StringComparison.Ordinal);
        Assert.DoesNotContain("VANISHED", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mine_IntoSqliteStoreKeepsNamedRuns()
    {
        var log1 = WriteLog("v1.log", SyntheticCorpus.Login(50));
        var log2 = WriteLog("v2.log", SyntheticCorpus.Requests(50));
        var db = Path.Combine(_dir, "runs.db");

        await Run("mine", log1, "-o", db);
        await Run("mine", log2, "-o", db + "#release-2");
        var (code, output, _) = await Run("diff", db + "#v1.log", db);

        Assert.Equal(0, code);
        Assert.Contains("NEW (1)", output, StringComparison.Ordinal);
        Assert.Contains("VANISHED (1)", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mine_DelimitersOptionSplitsKeyValueTokens()
    {
        var log = WriteLog("kv.log", ["user=alice login", "user=bob login", "user=carol login"]);
        var output = Path.Combine(_dir, "kv.json");
        var (code, _, _) = await Run("mine", log, "-o", output, "--depth", "3", "--delimiters", "=");

        Assert.Equal(0, code);
        using var json = JsonDocument.Parse(File.ReadAllText(output));
        Assert.Equal("user <*> login", json.RootElement.GetProperty("templates")[0].GetProperty("pattern").GetString());
    }

    [Fact]
    public async Task Top_PrintsLimitedRowsForJsonInput()
    {
        var log = WriteLog("app.jsonl", SyntheticCorpus.Errors(30).Concat(SyntheticCorpus.CacheMiss(20)).Select(m => "{\"msg\":\"" + m + "\"}"));
        var (code, output, _) = await Run("top", log, "-n", "1", "-f", "json", "--field", "msg");

        Assert.Equal(0, code);
        Assert.Contains("50 lines, 2 templates", output, StringComparison.Ordinal);
        Assert.Contains("ERROR payment gateway", output, StringComparison.Ordinal);
        Assert.DoesNotContain("cache miss", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("frobnicate")]
    [InlineData("mine")]
    [InlineData("diff", "only-one.json")]
    [InlineData("top", "x.log", "--bogus", "1")]
    public async Task InvalidUsage_ReturnsExitCode2(params string[] args)
    {
        var (code, _, err) = await Run(args);
        Assert.Equal(2, code);
        Assert.False(string.IsNullOrWhiteSpace(err));
    }

    [Fact]
    public async Task Diff_MissingSnapshotReturnsExitCode1()
    {
        var (code, _, err) = await Run("diff", Path.Combine(_dir, "a.json"), Path.Combine(_dir, "b.json"));
        Assert.Equal(1, code);
        Assert.Contains("does not exist", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Help_PrintsUsage()
    {
        var (code, output, _) = await Run();
        Assert.Equal(0, code);
        Assert.Contains("logclust mine", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_SupportsEqualsSyntaxAndNegativeNumbers()
    {
        var cli = CliArguments.Parse(["diff", "a", "b", "--min-ratio=2.5", "--min-count", "-1"]);
        Assert.Equal(2.5, cli.GetDouble("--min-ratio", 3));
        Assert.Equal(-1, cli.GetInt("--min-count", 1));
        Assert.Equal(["a", "b"], cli.Positionals);
    }

    [Theory]
    [InlineData("mine", "a.log", "-o", "-f", "json")]
    [InlineData("top", "a.log", "-n", "--format", "json")]
    public void Parse_RejectsOptionAsValue(params string[] args)
    {
        var ex = Assert.Throws<UsageException>(() => CliArguments.Parse(args));
        Assert.Contains("requires a value", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mine_OptionAsValue_ReturnsExitCode2()
    {
        var (code, _, err) = await Run("mine", WriteLog("a.log", ["x"]), "-o", "-f", "json");
        Assert.Equal(2, code);
        Assert.Contains("requires a value", err, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_AcceptsDashAndNegativeNumberAsValue()
    {
        var mine = CliArguments.Parse(["mine", "-", "-o", "-"]);
        Assert.Equal("-", mine.GetString("--output"));
        Assert.Equal(["-"], mine.Positionals);

        var top = CliArguments.Parse(["top", "a.log", "--depth", "-1"]);
        Assert.Equal(-1, top.GetInt("--depth", 0));
    }

    [Fact]
    public void Parse_EqualsFormAllowsDashValue()
    {
        var cli = CliArguments.Parse(["top", "a.log", "--field=-x"]);
        Assert.Equal("-x", cli.GetString("--field"));
    }
}
