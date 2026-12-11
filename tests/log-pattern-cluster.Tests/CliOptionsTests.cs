// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Text.Json;

namespace LogPatternCluster.Tests;

/// <summary>End-to-end checks that each documented CLI option reaches the miner, reader or report.</summary>
public sealed class CliOptionsTests : IDisposable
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

    private static IEnumerable<string> JobLines(string name, int count) =>
        Enumerable.Repeat($"job {name} started", count);

    [Fact]
    public async Task Depth_ControlsPrefixRouting()
    {
        var log = WriteLog("jobs.log", JobLines("alpha", 10).Concat(JobLines("beta", 10)));

        var (deep, deepOut, _) = await Run("top", log, "--depth", "4");
        Assert.Equal(0, deep);
        Assert.Contains("20 lines, 2 templates", deepOut, StringComparison.Ordinal);

        var (shallow, shallowOut, _) = await Run("top", log, "--depth", "3");
        Assert.Equal(0, shallow);
        Assert.Contains("20 lines, 1 templates", shallowOut, StringComparison.Ordinal);
        Assert.Contains("job <*> started", shallowOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sim_OneKeepsDistinctLinesApart()
    {
        var log = WriteLog("jobs.log", JobLines("alpha", 10).Concat(JobLines("beta", 10)));

        var (code, output, _) = await Run("top", log, "--depth", "3", "--sim", "1");

        Assert.Equal(0, code);
        Assert.Contains("2 templates", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MaxChildren_OneRoutesEverythingThroughWildcard()
    {
        var log = WriteLog("one.log", Enumerable.Repeat("alpha one", 5).Concat(Enumerable.Repeat("beta one", 5)));

        var (defaultCode, defaultOut, _) = await Run("top", log);
        Assert.Equal(0, defaultCode);
        Assert.Contains("10 lines, 2 templates", defaultOut, StringComparison.Ordinal);

        var (code, output, _) = await Run("top", log, "--max-children", "1");
        Assert.Equal(0, code);
        Assert.Contains("10 lines, 1 templates", output, StringComparison.Ordinal);
        Assert.Contains("<*> one", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Samples_ZeroStoresNoSamples()
    {
        var log = WriteLog("login.log", SyntheticCorpus.Login(20));
        var none = Path.Combine(_dir, "none.json");
        var some = Path.Combine(_dir, "some.json");

        Assert.Equal(0, (await Run("mine", log, "-o", none, "--samples", "0")).Code);
        Assert.Equal(0, (await Run("mine", log, "-o", some, "--samples", "2")).Code);

        using (var json = JsonDocument.Parse(File.ReadAllText(none)))
        {
            var templates = json.RootElement.GetProperty("templates").EnumerateArray().ToList();
            Assert.NotEmpty(templates);
            Assert.All(templates, t => Assert.Equal(0, t.GetProperty("samples").GetArrayLength()));
        }

        using (var json = JsonDocument.Parse(File.ReadAllText(some)))
        {
            var templates = json.RootElement.GetProperty("templates").EnumerateArray().ToList();
            Assert.NotEmpty(templates);
            Assert.All(templates, t =>
            {
                var count = t.GetProperty("samples").GetArrayLength();
                Assert.InRange(count, 1, 2);
            });
        }
    }

    [Fact]
    public async Task Mine_PrintsSummaryLine()
    {
        var log = WriteLog("login.log", SyntheticCorpus.Login(400));
        var output = Path.Combine(_dir, "summary.json");

        var (code, stdout, _) = await Run("mine", log, "-o", output);

        Assert.Equal(0, code);
        Assert.Equal($"400 lines -> 1 templates written to {output}", stdout.TrimEnd('\r', '\n'));
    }

    [Fact]
    public async Task Format_JournalViaCli()
    {
        var file = Path.Combine(_dir, "journal.export");
        File.WriteAllText(file, "MESSAGE=disk full on sda1\n_PID=1\n\nMESSAGE=disk full on sdb2\n\n");

        var (code, output, _) = await Run("top", file, "-f", "journal");

        Assert.Equal(0, code);
        Assert.Contains("2 lines, 1 templates", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Format_NameIsCaseInsensitiveAndAcceptsEqualsSyntax()
    {
        var log = Path.Combine(_dir, "app.jsonl");
        File.WriteAllLines(log, SyntheticCorpus.Errors(10).Concat(SyntheticCorpus.CacheMiss(10)).Select(m => "{\"msg\":\"" + m + "\"}"));

        var (canonicalCode, canonical, _) = await Run("top", log, "-f", "json", "--field", "msg");
        var (equalsCode, equals, _) = await Run("top", log, "--format=JSONL", "--field=msg");

        Assert.Equal(0, canonicalCode);
        Assert.Equal(0, equalsCode);
        Assert.Contains("20 lines, 2 templates", equals, StringComparison.Ordinal);
        Assert.Equal(canonical, equals);
    }

    [Fact]
    public async Task Field_NestedPathViaCli()
    {
        var log = WriteLog("nested.jsonl", Enumerable.Repeat("{\"log\":{\"msg\":\"cache warm\"}}", 3));
        var output = Path.Combine(_dir, "nested.json");

        var (code, _, _) = await Run("mine", log, "-o", output, "-f", "json", "--field", "log.msg");

        Assert.Equal(0, code);
        using var json = JsonDocument.Parse(File.ReadAllText(output));
        var templates = json.RootElement.GetProperty("templates");
        Assert.Equal(1, templates.GetArrayLength());
        Assert.Equal("cache warm", templates[0].GetProperty("pattern").GetString());
    }

    [Fact]
    public async Task Diff_MinCountSuppressesRareNewTemplates()
    {
        var before = WriteLog("before.log", SyntheticCorpus.Login(400));
        var after = WriteLog("after.log", SyntheticCorpus.Login(400, 9).Concat(SyntheticCorpus.Errors(5)));
        var a = Path.Combine(_dir, "before.json");
        var b = Path.Combine(_dir, "after.json");
        Assert.Equal(0, (await Run("mine", before, "-o", a)).Code);
        Assert.Equal(0, (await Run("mine", after, "-o", b)).Code);

        var (suppressedCode, suppressed, _) = await Run("diff", a, b, "--min-count", "10");
        Assert.Equal(0, suppressedCode);
        Assert.Contains("No new, vanished or spiking templates.", suppressed, StringComparison.Ordinal);

        var (shownCode, shown, _) = await Run("diff", a, b, "--min-count", "5");
        Assert.Equal(0, shownCode);
        Assert.Contains("NEW (1)", shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diff_MinRatioNotAboveOneIsUsageError()
    {
        var (code, _, err) = await Run("diff", Path.Combine(_dir, "a.json"), Path.Combine(_dir, "b.json"), "--min-ratio", "1");

        Assert.Equal(2, code);
        Assert.Contains("--min-ratio", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diff_NonNumericRatioIsUsageError()
    {
        var (code, _, err) = await Run("diff", Path.Combine(_dir, "a.json"), Path.Combine(_dir, "b.json"), "--min-ratio", "abc");

        Assert.Equal(2, code);
        Assert.Contains("--min-ratio", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mine_SameRunNameReplacesPreviousRun()
    {
        var log1 = WriteLog("v1.log", SyntheticCorpus.Login(50));
        var log2 = WriteLog("v2.log", SyntheticCorpus.Requests(50));
        var db = Path.Combine(_dir, "runs.db");

        Assert.Equal(0, (await Run("mine", log1, "-o", db + "#same")).Code);
        Assert.Equal(0, (await Run("mine", log2, "-o", db + "#same")).Code);

        using var store = new TemplateStore(db);
        Assert.Equal(["same"], store.ListRuns());
        var snapshot = store.Load("same");
        Assert.Equal(50, snapshot.TotalLines);
        Assert.All(snapshot.Templates, t => Assert.StartsWith("request", t.Pattern, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Mine_DefaultRunNameIsInputFileName()
    {
        var log = WriteLog("v1.log", SyntheticCorpus.Login(20));
        var db = Path.Combine(_dir, "runs.db");

        Assert.Equal(0, (await Run("mine", log, "-o", db)).Code);

        using var store = new TemplateStore(db);
        Assert.Equal(["v1.log"], store.ListRuns());
    }

    [Theory]
    [InlineData("mine", "--help")]
    [InlineData("diff", "-h")]
    public async Task HelpFlagAfterCommandPrintsUsage(params string[] args)
    {
        var (code, output, _) = await Run(args);

        Assert.Equal(0, code);
        Assert.Contains("Usage:", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Top_NonPositiveNIsUsageError()
    {
        var log = WriteLog("x.log", SyntheticCorpus.Login(5));

        var (code, _, err) = await Run("top", log, "-n", "0");

        Assert.Equal(2, code);
        Assert.Contains("-n", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownFormat_Fails()
    {
        var log = WriteLog("x.log", SyntheticCorpus.Login(5));

        var (code, _, _) = await Run("top", log, "-f", "xml");

        Assert.NotEqual(0, code);
    }
}
