// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace LogPatternCluster.Tests;

/// <summary>
/// Sets <see cref="CultureInfo.CurrentCulture"/> and <see cref="CultureInfo.CurrentUICulture"/> for the lifetime
/// of a scope and restores the previous cultures on dispose. Tests that use it belong to the "Culture" collection.
/// </summary>
internal sealed class CultureScope : IDisposable
{
    private readonly CultureInfo _culture;
    private readonly CultureInfo _uiCulture;

    public CultureScope(string name)
    {
        _culture = CultureInfo.CurrentCulture;
        _uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var target = CultureInfo.GetCultureInfo(name);
            CultureInfo.CurrentCulture = target;
            CultureInfo.CurrentUICulture = target;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.CurrentUICulture = _uiCulture;
    }
}

[Collection("Culture")]
public sealed class UnicodeAndCultureTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("logclust-unicode-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task<(int Code, string Out, string Err)> Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await new Commands(stdout, stderr).RunAsync(args);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private static TemplateSnapshot Snap(int total, params Template[] templates) =>
        new("src.log", new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero), total, templates);

    private static Template Tmpl(string pattern, long count) =>
        new(Template.IdFor(pattern), pattern, count, []);

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public async Task Cli_NumbersParseWithCommaDecimalCulture(string culture)
    {
        using var _ = new CultureScope(culture);
        var log = Path.Combine(_dir, "app.log");
        File.WriteAllLines(log, ["user 1 ok", "user 2 ok", "disk 3 full"]);
        var before = Path.Combine(_dir, "before.json");
        var after = Path.Combine(_dir, "after.json");
        SnapshotFile.Write(before, Snap(100, Tmpl("user <NUM> ok", 10)), "before");
        SnapshotFile.Write(after, Snap(100, Tmpl("user <NUM> ok", 40)), "after");

        var top = await Run("top", log, "--sim", "0.5");
        var diff = await Run("diff", before, after, "--min-ratio", "2.5");
        var comma = await Run("top", log, "--sim", "0,5");

        Assert.Equal(0, top.Code);
        Assert.Empty(top.Err);
        Assert.Equal(0, diff.Code);
        Assert.Empty(diff.Err);
        // Documented: only the invariant '.' is accepted as a decimal separator, even under de-DE and tr-TR.
        Assert.Equal(2, comma.Code);
        Assert.Contains("--sim expects a number, got '0,5'", comma.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void Report_UsesInvariantFormattingUnderDeDe()
    {
        using var _ = new CultureScope("de-DE");
        var snapshot = Snap(3, Tmpl("a <NUM>", 1));
        using var writer = new StringWriter();

        ReportWriter.WriteTop(writer, snapshot, 10);

        var text = writer.ToString();
        Assert.Contains("33.33%", text, StringComparison.Ordinal);
        Assert.DoesNotContain("33,33%", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    public void Store_RoundTripsCreatedUtcUnderAnyCulture(string culture)
    {
        using var _ = new CultureScope(culture);
        using var connection = new SqliteConnection("Data Source=:memory:");
        using var store = new TemplateStore(connection);
        var snapshot = Snap(5, Tmpl("a <NUM>", 5));

        store.Save("run", snapshot);
        var loaded = store.Load("run");

        Assert.Equal(snapshot.CreatedUtc, loaded.CreatedUtc);
        // The stored text is the invariant "O" form, independent of the calendar of the current culture.
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT created_utc FROM runs WHERE name = 'run';";
        Assert.Equal("2026-03-01T10:00:00.0000000+00:00", (string?)cmd.ExecuteScalar());
    }

    [Fact]
    public void LogFormatParser_TurkishCultureIsStillRecognised()
    {
        using var _ = new CultureScope("tr-TR");

        // Under tr-TR, ToUpper("plain") yields "PLAİN" (dotted capital I); ToUpperInvariant keeps "PLAIN".
        Assert.Equal(LogFormat.Plain, LogFormatParser.Parse("plain"));
        Assert.Equal(LogFormat.Plain, LogFormatParser.Parse("PLAIN"));
        Assert.Equal(LogFormat.JsonLines, LogFormatParser.Parse("json"));
        Assert.Equal(LogFormat.JsonLines, LogFormatParser.Parse("jsonlines"));
        Assert.Equal(LogFormat.Journal, LogFormatParser.Parse("export"));
    }

    [Fact]
    public void Masker_MasksArabicIndicDigitsConsistently()
    {
        var masker = new Masker();

        // NOTE: \d is Unicode-aware in .NET, so Arabic-Indic digits (U+0661..U+0663) are masked like ASCII digits.
        // This pins the current behaviour; the placeholder does not preserve the script of the original digits.
        Assert.Equal("user <NUM> logged in", masker.Mask("user ١٢٣ logged in"));
        Assert.Equal(masker.Mask("user 123 logged in"), masker.Mask("user ١٢٣ logged in"));
    }

    [Fact]
    public void Miner_ClustersCyrillicAndCjkLines()
    {
        var miner = new TemplateMiner();

        foreach (var line in new[]
        {
            "Пользователь 12 вошёл",
            "Пользователь 47 вошёл",
            "用户 99 登录",
            "用户 3 登录",
            "🚀 deploy 7 ok",
            "🚀 deploy 9 ok",
        })
        {
            miner.Add(line);
        }

        var patterns = miner.Snapshot("mixed.log").Templates.Select(t => t.Pattern).ToList();
        Assert.Equal(3, patterns.Count);
        Assert.Contains("Пользователь <NUM> вошёл", patterns, StringComparer.Ordinal);
        Assert.Contains("用户 <NUM> 登录", patterns, StringComparer.Ordinal);
        Assert.Contains("🚀 deploy <NUM> ok", patterns, StringComparer.Ordinal);
    }

    [Fact]
    public void Json_And_Db_Snapshots_PreserveNonBmpCharacters()
    {
        const string pattern = "🚀 deploy <NUM> ✓ 日本語 𝔘𝔫𝔦𝔠𝔬𝔡𝔢 🇺🇦";
        var snapshot = new TemplateSnapshot(
            "🚀 release.log",
            new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero),
            7,
            [new Template(Template.IdFor(pattern), pattern, 7, ["🚀 deploy 1 ✓ 日本語 🇺🇦", "🚀 deploy 2 ✓"])]);
        var json = Path.Combine(_dir, "unicode.json");
        var db = Path.Combine(_dir, "unicode.db");

        SnapshotFile.Write(json, snapshot, "run");
        SnapshotFile.Write(db, snapshot, "run");

        foreach (var loaded in new[] { SnapshotFile.Read(json), SnapshotFile.Read(db) })
        {
            Assert.Equal(snapshot.Source, loaded.Source);
            Assert.Equal(pattern, loaded.Templates[0].Pattern);
            Assert.Equal(snapshot.Templates[0].Samples, loaded.Templates[0].Samples);
        }
    }

    [Fact]
    public async Task Reader_InvalidUtf8BytesBecomeReplacementCharacterWithoutThrowing()
    {
        // 0xC3 followed by '(' is an invalid sequence, and 0xFF is never valid in UTF-8.
        byte[] data = [.. Encoding.ASCII.GetBytes("bad "), 0xC3, 0x28, 0xFF, .. Encoding.ASCII.GetBytes(" end\n")];
        var reader = new LogReader();
        using var stream = new MemoryStream(data);

        var lines = new List<string>();
        await foreach (var line in reader.ReadAsync(stream))
        {
            lines.Add(line);
        }

        Assert.Equal(["bad \uFFFD(\uFFFD end"], lines);
    }
}
