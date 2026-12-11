// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Collections;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace LogPatternCluster.Tests;

public sealed class TemplateStoreFileTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("logclust-store-");

    public void Dispose() => _dir.Delete(recursive: true);

    private string DbPath => Path.Combine(_dir.FullName, "store.db");

    private static TemplateSnapshot Snapshot(long total, params Template[] templates) => new(
        "app.log",
        new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero),
        total,
        templates);

    private static Template T(string pattern, long count, params string[] samples) =>
        new(Template.IdFor(pattern), pattern, count, samples);

    [Fact]
    public void FileStore_PersistsAcrossInstances()
    {
        var snap = Snapshot(42,
            T("a <*>", 7, "a 1", "a 2"),
            T("b", 3));

        using (var s = new TemplateStore(DbPath))
        {
            s.Save("v1", snap);
        }

        using var reopened = new TemplateStore(DbPath);
        var loaded = reopened.Load("v1");

        Assert.Equal(snap.Source, loaded.Source);
        Assert.Equal(snap.TotalLines, loaded.TotalLines);
        Assert.Equal(snap.CreatedUtc, loaded.CreatedUtc);
        Assert.Equal(snap.Templates.Count, loaded.Templates.Count);
        for (var i = 0; i < snap.Templates.Count; i++)
        {
            Assert.Equal(snap.Templates[i].Id, loaded.Templates[i].Id);
            Assert.Equal(snap.Templates[i].Pattern, loaded.Templates[i].Pattern);
            Assert.Equal(snap.Templates[i].Count, loaded.Templates[i].Count);
            Assert.Equal(snap.Templates[i].Samples, loaded.Templates[i].Samples);
        }
    }

    [Fact]
    public void FileStore_ReleasesFileOnDispose()
    {
        var store = new TemplateStore(DbPath);
        store.Save("v1", Snapshot(1, T("a", 1)));
        store.Dispose();

        File.Delete(DbPath);

        Assert.False(File.Exists(DbPath));
        Assert.DoesNotContain(_dir.GetFiles(), f => f.Name.EndsWith("-journal", StringComparison.Ordinal) || f.Name.EndsWith("-wal", StringComparison.Ordinal));
    }

    [Fact]
    public void Dispose_ClosesOnlyOwnedConnections()
    {
        using var notOwned = new SqliteConnection("Data Source=:memory:");
        var kept = new TemplateStore(notOwned, ownsConnection: false);
        kept.Dispose();
        Assert.Equal(System.Data.ConnectionState.Open, notOwned.State);

        var connection = new SqliteConnection("Data Source=:memory:");
        var owned = new TemplateStore(connection, ownsConnection: true);
        owned.Dispose();
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
    }

    [Fact]
    public void Save_RunNameWithSqlMetacharactersIsStoredLiterally()
    {
        const string hostile = "x'); DROP TABLE runs;--";
        using var connection = new SqliteConnection("Data Source=:memory:");
        using var store = new TemplateStore(connection, ownsConnection: false);

        store.Save(hostile, Snapshot(5, T("a", 1)));
        store.Save("other", Snapshot(6, T("b", 2)));

        Assert.Equal([hostile, "other"], store.ListRuns());
        Assert.Equal(5, store.Load(hostile).TotalLines);
        Assert.Equal(6, store.Load("other").TotalLines);
    }

    [Fact]
    public void Save_UnicodePatternsAndSamplesRoundTrip()
    {
        const string pattern = "ошибка <*> \"quoted\" 用户 \U0001F525";
        string[] samples =
        [
            "tab\there",
            "new\nline",
            "back\\slash",
            "say \"hi\"",
            "fire \U0001F525",
        ];
        using var connection = new SqliteConnection("Data Source=:memory:");
        using var store = new TemplateStore(connection, ownsConnection: false);

        store.Save("u", Snapshot(1, T(pattern, 1, samples)));

        var loaded = store.Load("u").Templates.Single();
        Assert.Equal(pattern, loaded.Pattern, StringComparer.Ordinal);
        Assert.Equal(samples.Length, loaded.Samples.Count);
        for (var i = 0; i < samples.Length; i++)
        {
            Assert.Equal(samples[i], loaded.Samples[i], StringComparer.Ordinal);
        }
    }

    [Fact]
    public void Save_CountsAboveInt32RoundTrip()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        using var store = new TemplateStore(connection, ownsConnection: false);

        store.Save("big", new TemplateSnapshot("app.log", DateTimeOffset.UnixEpoch, 9_000_000_000, [T("a", 5_000_000_000)]));

        var loaded = store.Load("big");
        Assert.Equal(9_000_000_000, loaded.TotalLines);
        Assert.Equal(5_000_000_000, loaded.Templates.Single().Count);
    }

    [Fact]
    public void Save_CreatedUtcWithOffsetKeepsInstantAndOffset()
    {
        var created = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(2));
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            using var connection = new SqliteConnection("Data Source=:memory:");
            using var store = new TemplateStore(connection, ownsConnection: false);

            store.Save("tz", new TemplateSnapshot("app.log", created, 1, []));

            var loaded = store.Load("tz").CreatedUtc;
            Assert.Equal(created.UtcDateTime, loaded.UtcDateTime);
            Assert.Equal(created.Offset, loaded.Offset);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Save_EmptyTemplateListRoundTrips()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        using var store = new TemplateStore(connection, ownsConnection: false);

        store.Save("empty", Snapshot(0));

        var loaded = store.Load("empty");
        Assert.Equal(0, loaded.TotalLines);
        Assert.Empty(loaded.Templates);
    }

    [Fact]
    public void Load_OrdersByCountThenPattern()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        using var store = new TemplateStore(connection, ownsConnection: false);

        store.Save("ord", Snapshot(19, T("b", 5), T("a", 5), T("c", 9)));

        Assert.Equal(["c", "a", "b"], store.Load("ord").Templates.Select(t => t.Pattern));
    }

    [Fact]
    public void Save_FailureRollsBackAndKeepsPreviousRun()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        using var store = new TemplateStore(connection, ownsConnection: false);
        store.Save("v1", Snapshot(10, T("a", 4, "a 1"), T("b", 2)));

        var bad = new TemplateSnapshot("app.log", DateTimeOffset.UnixEpoch, 99, new ThrowingList());

        var ex = Assert.Throws<InvalidOperationException>(() => store.Save("v1", bad));
        Assert.Equal("boom", ex.Message);

        var loaded = store.Load("v1");
        Assert.Equal(10, loaded.TotalLines);
        Assert.Equal(["a", "b"], loaded.Templates.Select(t => t.Pattern));
        Assert.Equal(["v1"], store.ListRuns());
    }

    [Fact]
    public void Save_ManyTemplates()
    {
        const int count = 20_000;
        var templates = new List<Template>(count);
        for (var i = 0; i < count; i++)
        {
            templates.Add(T($"pattern {i} <*>", i + 1, $"sample {i}"));
        }

        using var connection = new SqliteConnection("Data Source=:memory:");
        using var store = new TemplateStore(connection, ownsConnection: false);

        store.Save("many", Snapshot(count, templates.ToArray()));

        Assert.Equal(count, store.Load("many").Templates.Count);
    }

    /// <summary>Yields two templates, then throws, to simulate a failure in the middle of a save.</summary>
    private sealed class ThrowingList : IReadOnlyList<Template>
    {
        public int Count => throw new NotSupportedException();

        public Template this[int index] => throw new NotSupportedException();

        public IEnumerator<Template> GetEnumerator()
        {
            yield return T("a", 4, "a 1");
            yield return T("b", 2);
            throw new InvalidOperationException("boom");
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
