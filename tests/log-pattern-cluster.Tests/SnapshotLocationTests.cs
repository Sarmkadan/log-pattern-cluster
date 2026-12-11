// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster.Tests;

public sealed class SnapshotLocationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "snapshot-location-" + Guid.NewGuid().ToString("N"));

    public SnapshotLocationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static TemplateSnapshot Sample(long total) => new(
        "app.log",
        new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero),
        total,
        [new Template(Template.IdFor("a <*>"), "a <*>", 7, ["a 1"])]);

    [Theory]
    [InlineData("runs.db#r42", "runs.db", "r42")]
    [InlineData("runs.db", "runs.db", null)]
    [InlineData("runs.SQLite3#a", "runs.SQLite3", "a")]
    [InlineData("runs.db#issue#42", "runs.db", "issue#42")]
    [InlineData("reports/app#1.json", "reports/app#1.json", null)]
    [InlineData("build#42/runs.db", "build#42/runs.db", null)]
    [InlineData("build#42/runs.db#r1", "build#42/runs.db", "r1")]
    [InlineData("#x.json", "#x.json", null)]
    public void Split_Cases(string input, string expectedPath, string? expectedRun)
    {
        var (path, run) = SnapshotFile.Split(input);

        Assert.Equal(expectedPath, path);
        Assert.Equal(expectedRun, run);
    }

    [Fact]
    public void Split_EmptyRunNameThrows()
    {
        var ex = Assert.Throws<ArgumentException>(() => SnapshotFile.Split("runs.db#"));

        Assert.Contains("Run name after '#' is empty", ex.Message);
    }

    [Theory]
    [InlineData("a.db", true)]
    [InlineData("a.SQLITE", true)]
    [InlineData("build#42/runs.db", true)]
    [InlineData("a.db#x", true)]
    [InlineData("a.json", false)]
    [InlineData("app#1.json", false)]
    [InlineData("a.db.json", false)]
    public void IsDatabase_Cases(string location, bool expected)
    {
        Assert.Equal(expected, SnapshotFile.IsDatabase(location));
    }

    [Fact]
    public void WriteThenRead_JsonPathContainingHash()
    {
        var location = Path.Combine(_dir, "app#1.json");

        SnapshotFile.Write(location, Sample(12), "unused");

        Assert.Equal(["app#1.json"], Directory.EnumerateFiles(_dir).Select(file => Path.GetFileName(file)).ToArray());
        Assert.Equal(12, SnapshotFile.Read(location).TotalLines);
    }

    [Fact]
    public void WriteThenRead_RunNameContainingHash()
    {
        var databasePath = Path.Combine(_dir, "runs.db");
        var location = databasePath + "#issue#42";

        SnapshotFile.Write(location, Sample(34), "unused");

        Assert.Equal(34, SnapshotFile.Read(location).TotalLines);
        using var store = new TemplateStore(databasePath);
        Assert.Equal(["issue#42"], store.ListRuns());
    }
}
