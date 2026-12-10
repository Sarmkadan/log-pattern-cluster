// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using Microsoft.Data.Sqlite;

namespace LogPatternCluster.Tests;

public sealed class TemplateStoreTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public void Dispose() => _connection.Dispose();

    private static TemplateSnapshot Sample(long total) => new(
        "app.log",
        new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero),
        total,
        [new Template(Template.IdFor("a <*>"), "a <*>", 7, ["a 1", "a 2"]), new Template(Template.IdFor("b"), "b", 3, [])]);

    [Fact]
    public void SaveAndLoad_RoundTripsSnapshot()
    {
        using var store = new TemplateStore(_connection);
        store.Save("v1", Sample(10));

        var loaded = store.Load("v1");

        Assert.Equal(10, loaded.TotalLines);
        Assert.Equal("app.log", loaded.Source);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero), loaded.CreatedUtc);
        Assert.Equal(2, loaded.Templates.Count);
        Assert.Equal(["a 1", "a 2"], loaded.Templates[0].Samples);
    }

    [Fact]
    public void Load_WithoutNameReturnsLatestAndListRunsKeepsOrder()
    {
        using var store = new TemplateStore(_connection);
        store.Save("v1", Sample(10));
        store.Save("v2", Sample(20));

        Assert.Equal(20, store.Load().TotalLines);
        Assert.Equal(["v1", "v2"], store.ListRuns());
    }

    [Fact]
    public void Save_SameNameReplacesRun()
    {
        using var store = new TemplateStore(_connection);
        store.Save("v1", Sample(10));
        store.Save("v1", Sample(99));

        Assert.Equal(["v1"], store.ListRuns());
        Assert.Equal(99, store.Load("v1").TotalLines);
        Assert.Equal(2, store.Load("v1").Templates.Count);
    }

    [Fact]
    public void Load_MissingRunThrows()
    {
        using var store = new TemplateStore(_connection);
        Assert.Throws<KeyNotFoundException>(() => store.Load("nope"));
        Assert.Throws<KeyNotFoundException>(() => store.Load());
    }
}
