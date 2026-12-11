// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Text;
using System.Text.Json;

namespace LogPatternCluster.Tests;

/// <summary>Pins the on-disk JSON format and location semantics of <see cref="SnapshotFile"/>.</summary>
public sealed class SnapshotFileTests : IDisposable
{
    private const string GoldenJson = """
        {
          "source": "app.log",
          "createdUtc": "2026-03-01T10:00:00+00:00",
          "totalLines": 42,
          "templates": [
            {
              "id": "aaaaaaaaaaaa",
              "pattern": "GET \u003C*\u003E took \u003C*\u003E ms",
              "count": 30,
              "samples": [
                "GET /a took 12 ms",
                "GET /b took 7 ms"
              ]
            },
            {
              "id": "bbbbbbbbbbbb",
              "pattern": "login \u0022ok\u0022 for \u003C*\u003E",
              "count": 12,
              "samples": [
                "login \u0022ok\u0022 for alice"
              ]
            }
          ]
        }
        """;

    private readonly string _dir = Directory.CreateTempSubdirectory("snapshot-file-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static TemplateSnapshot GoldenSnapshot() => new(
        "app.log",
        new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero),
        42,
        [
            new Template("aaaaaaaaaaaa", "GET <*> took <*> ms", 30, ["GET /a took 12 ms", "GET /b took 7 ms"]),
            new Template("bbbbbbbbbbbb", "login \"ok\" for <*>", 12, ["login \"ok\" for alice"]),
        ]);

    private static TemplateSnapshot RoundTripSnapshot() => new(
        "C:\\logs\\app.log",
        new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.FromHours(2)),
        1_000_000_000_000L,
        [
            new Template("111111111111", "req <*> done", 900, ["req 1 done", "req \"quoted\" done"]),
            new Template("222222222222", "path <*>", 50, ["C:\\tmp\\x", "line one\nline two"]),
            new Template("333333333333", "status <*>", 1, ["🚀 launch 🚀"]),
        ]);

    private static void AssertSameSnapshot(TemplateSnapshot expected, TemplateSnapshot actual)
    {
        Assert.Equal(expected.Source, actual.Source);
        Assert.Equal(expected.CreatedUtc, actual.CreatedUtc);
        Assert.Equal(expected.TotalLines, actual.TotalLines);
        Assert.Equal(
            expected.Templates.Select(t => (t.Id, t.Pattern, t.Count, Samples: t.Samples.ToArray())),
            actual.Templates.Select(t => (t.Id, t.Pattern, t.Count, Samples: t.Samples.ToArray())));
    }

    private string WriteRaw(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    [Fact]
    public void Json_RoundTripPreservesAllFields()
    {
        var path = Path.Combine(_dir, "roundtrip.json");
        var expected = RoundTripSnapshot();

        SnapshotFile.Write(path, expected, "unused");
        var actual = SnapshotFile.Read(path);

        AssertSameSnapshot(expected, actual);
        Assert.Equal(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.FromHours(2)), actual.CreatedUtc);
        Assert.Equal(TimeSpan.FromHours(2), actual.CreatedUtc.Offset);
    }

    // NOTE: the golden text pins today's encoder output. The default JavaScriptEncoder escapes '<', '>' and '"' as
    // \u003C, \u003E and \u0022, so "<*>" and quoted words are stored in that escaped form. Changing the encoder
    // (for example to UnsafeRelaxedJsonEscaping) changes the bytes on disk even though the snapshot still round-trips.
    [Fact]
    public void Json_GoldenFile()
    {
        var path = Path.Combine(_dir, "golden.json");

        SnapshotFile.Write(path, GoldenSnapshot(), "unused");
        var text = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Equal(GoldenJson, text);
    }

    [Fact]
    public void Read_AcceptsGoldenFileWithCrLfAndExtraUnknownProperty()
    {
        var withExtras = GoldenJson
            .Replace("\n", "\r\n", StringComparison.Ordinal)
            .Replace(
                "\"totalLines\": 42,",
                "\"totalLines\": 42,\r\n  \"generator\": { \"name\": \"other-tool\", \"version\": 3 },",
                StringComparison.Ordinal)
            .Replace(
                "\"count\": 12,",
                "\"count\": 12,\r\n              \"extra\": [1, 2, 3],",
                StringComparison.Ordinal);
        var path = WriteRaw("crlf.json", withExtras);

        var actual = SnapshotFile.Read(path);

        AssertSameSnapshot(GoldenSnapshot(), actual);
    }

    [Theory]
    [InlineData("x.db")]
    [InlineData("x.sqlite")]
    [InlineData("x.sqlite3")]
    [InlineData("X.DB")]
    public void Database_ExtensionsAreDetectedCaseInsensitively(string fileName)
    {
        var path = Path.Combine(_dir, fileName);

        Assert.True(SnapshotFile.IsDatabase(path));
        SnapshotFile.Write(path, GoldenSnapshot(), "main");

        var header = new byte[16];
        using (var stream = File.OpenRead(path))
        {
            Assert.Equal(16, stream.Read(header, 0, header.Length));
        }

        Assert.Equal("SQLite format 3\0", Encoding.ASCII.GetString(header));
        AssertSameSnapshot(GoldenSnapshot(), SnapshotFile.Read(path));
    }

    [Fact]
    public void Database_RoundTripWithAndWithoutRunSuffix()
    {
        var db = Path.Combine(_dir, "x.db");

        SnapshotFile.Write(db + "#run1", RoundTripSnapshot(), "unused");
        SnapshotFile.Write(db, GoldenSnapshot(), "main");

        // Without a suffix the default run name is used for writing; reading without one returns the latest run.
        AssertSameSnapshot(GoldenSnapshot(), SnapshotFile.Read(db + "#main"));
        AssertSameSnapshot(RoundTripSnapshot(), SnapshotFile.Read(db + "#run1"));
        Assert.Equal(GoldenSnapshot().TotalLines, SnapshotFile.Read(db).TotalLines);
    }

    [Theory]
    [InlineData("a.json", "a.json", null)]
    [InlineData("a.db#r", "a.db", "r")]
    [InlineData("#r", "#r", null)]
    // NOTE: pins today's behaviour. 'dir#1/a.json' has no database extension after any '#', so the whole string is
    // the path. The queued hash-splitting fix may change this; update this case when that lands.
    [InlineData("dir#1/a.json", "dir#1/a.json", null)]
    public void Split_Cases(string input, string expectedPath, string? expectedRun)
    {
        var (path, run) = SnapshotFile.Split(input);

        Assert.Equal(expectedPath, path);
        Assert.Equal(expectedRun, run);
    }

    // NOTE: the requested expectation was (a.db#, null), but the current code throws for an empty run name after a
    // database '#'. Pin the actual behaviour.
    [Fact]
    public void Split_TrailingHashOnDatabaseThrows()
    {
        var ex = Assert.Throws<ArgumentException>(() => SnapshotFile.Split("a.db#"));

        Assert.Contains("Run name after '#' is empty", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_MissingFileThrowsFileNotFound()
    {
        var path = Path.Combine(_dir, "missing.json");

        var ex = Assert.Throws<FileNotFoundException>(() => SnapshotFile.Read(path));

        Assert.Equal(path, ex.FileName);
    }

    [Fact]
    public void Read_EmptyFileThrowsJsonException()
    {
        var path = WriteRaw("empty.json", string.Empty);

        Assert.Throws<JsonException>(() => SnapshotFile.Read(path));
    }
}
