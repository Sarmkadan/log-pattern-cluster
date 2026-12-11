// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Globalization;

namespace LogPatternCluster.Tests;

public class ReportWriterTests
{
    private static TemplateSnapshot Snap(string source, long total, params Template[] templates) =>
        new(source, DateTimeOffset.UnixEpoch, total, templates);

    private static Template Tmpl(string pattern, long count, params string[] samples) =>
        new(Template.IdFor(pattern), pattern, count, samples);

    private static string Render(Action<TextWriter> write)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        write(writer);
        return writer.ToString();
    }

    private static string[] Lines(string text) => text.TrimEnd('\n').Split('\n');

    private static string TopText(TemplateSnapshot snapshot, int top) =>
        Render(w => ReportWriter.WriteTop(w, snapshot, top));

    private static string DiffText(TemplateSnapshot before, TemplateSnapshot after, double minRatio = 3) =>
        Render(w => ReportWriter.WriteDiff(w, TemplateDiff.Compute(before, after, minRatio), before, after));

    private static void WithCulture(string name, Action action)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(name);
        try
        {
            action();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    private static TemplateSnapshot TwoTemplateSnapshot() =>
        Snap("src", 200, Tmpl("a <*>", 150), Tmpl("b", 50));

    [Fact]
    public void WriteTop_HeaderAndRowsAreAligned()
    {
        var snapshot = TwoTemplateSnapshot();

        var lines = Lines(TopText(snapshot, 10));

        Assert.Equal("200 lines, 2 templates", lines[0]);
        Assert.Equal("     COUNT   SHARE  ID            PATTERN", lines[1]);
        Assert.Equal("       150  75.00%  " + Template.IdFor("a <*>") + "  a <*>", lines[2]);
        Assert.StartsWith("        50  25.00%  ", lines[3], StringComparison.Ordinal);
    }

    [Fact]
    public void WriteTop_UsesInvariantCultureUnderGermanLocale()
    {
        WithCulture("de-DE", () =>
        {
            var lines = Lines(TopText(TwoTemplateSnapshot(), 10));

            Assert.Equal("200 lines, 2 templates", lines[0]);
            Assert.Contains("75.00%", lines[2], StringComparison.Ordinal);
            Assert.DoesNotContain("75,00%", lines[2], StringComparison.Ordinal);
            Assert.StartsWith("        50  25.00%  ", lines[3], StringComparison.Ordinal);
        });
    }

    [Fact]
    public void WriteTop_LimitsRows()
    {
        var snapshot = TwoTemplateSnapshot();

        Assert.Equal(3, Lines(TopText(snapshot, 1)).Length);
        Assert.Equal(4, Lines(TopText(snapshot, 10)).Length);
    }

    [Fact]
    public void WriteTop_ZeroLinesDoesNotDivideByZero()
    {
        var withRow = Snap("src", 0, Tmpl("a", 0));
        var lines = Lines(TopText(withRow, 10));

        Assert.Equal(3, lines.Length);
        Assert.Contains("0.00%", lines[2], StringComparison.Ordinal);

        var empty = Snap("src", 0);
        Assert.Equal(2, Lines(TopText(empty, 10)).Length);
    }

    [Fact]
    public void WriteDiff_EmptyReportPrintsNoChangesMessage()
    {
        var snapshot = Snap("same", 1000, Tmpl("a", 900), Tmpl("b", 90), Tmpl("c", 10));

        var lines = Lines(DiffText(snapshot, snapshot));

        Assert.Equal(3, lines.Length);
        Assert.Equal("No new, vanished or spiking templates.", lines[2]);
    }

    [Fact]
    public void WriteDiff_HeaderShowsSources()
    {
        var before = Snap("b.log", 1000, Tmpl("a", 900), Tmpl("b", 90), Tmpl("c", 10));
        var after = Snap("a.log", 1000, Tmpl("a", 900), Tmpl("b", 90), Tmpl("c", 10));

        var text = DiffText(before, after);

        Assert.Contains("before: 1000 lines, 3 templates (b.log)\n", text, StringComparison.Ordinal);
        Assert.Contains("after:  1000 lines, 3 templates (a.log)\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void WriteDiff_SectionsAppearInOrderAndOnlyWhenNonEmpty()
    {
        var before = Snap("before", 1000, Tmpl("a", 900), Tmpl("b", 90), Tmpl("old", 10));
        var after = Snap("after", 1000, Tmpl("a", 600), Tmpl("b", 300), Tmpl("fresh", 100));

        var lines = Lines(DiffText(before, after, minRatio: 3));

        var newIndex = Array.IndexOf(lines, "NEW (1)");
        var spikingIndex = Array.IndexOf(lines, "SPIKING (1)");
        var vanishedIndex = Array.IndexOf(lines, "VANISHED (1)");
        Assert.True(newIndex >= 0, "NEW section missing");
        Assert.True(spikingIndex > newIndex, "SPIKING must follow NEW");
        Assert.True(vanishedIndex > spikingIndex, "VANISHED must follow SPIKING");

        var onlyNewBefore = Snap("before", 1000, Tmpl("a", 900), Tmpl("b", 100));
        var onlyNewAfter = Snap("after", 1000, Tmpl("a", 800), Tmpl("b", 100), Tmpl("fresh", 100));
        var newOnlyText = DiffText(onlyNewBefore, onlyNewAfter);

        Assert.Contains("NEW (1)", newOnlyText, StringComparison.Ordinal);
        Assert.DoesNotContain("SPIKING", newOnlyText, StringComparison.Ordinal);
        Assert.DoesNotContain("VANISHED", newOnlyText, StringComparison.Ordinal);
    }

    [Fact]
    public void WriteDiff_SpikingRowFormat()
    {
        var before = Snap("before", 1000, Tmpl("a", 900), Tmpl("b", 90), Tmpl("old", 10));
        var after = Snap("after", 1000, Tmpl("a", 600), Tmpl("b", 300), Tmpl("fresh", 100));

        void Check()
        {
            var row = Lines(DiffText(before, after, minRatio: 3)).Single(l => l.Contains(" -> ", StringComparison.Ordinal));

            Assert.StartsWith("        90 -> 300        x3.3    ", row, StringComparison.Ordinal);
            Assert.Contains("  " + Template.IdFor("b") + "  b", row, StringComparison.Ordinal);
        }

        Check();
        WithCulture("de-DE", Check);
    }

    [Fact]
    public void WriteDiff_SampleLineOnlyWhenSamplesExist()
    {
        var before = Snap("before", 1000, Tmpl("a", 1000));
        var withSamples = Snap("after", 1000, Tmpl("a", 900), Tmpl("new one", 100, "raw one", "raw two"));

        var lines = Lines(DiffText(before, withSamples));

        var newRow = Array.FindIndex(lines, l => l.EndsWith("new one", StringComparison.Ordinal));
        Assert.True(newRow >= 0, "new template row missing");
        Assert.Equal("            e.g. raw one", lines[newRow + 1]);
        Assert.DoesNotContain(lines, l => l.Contains("raw two", StringComparison.Ordinal));

        var withoutSamples = Snap("after", 1000, Tmpl("a", 900), Tmpl("new one", 100));
        var plain = Lines(DiffText(before, withoutSamples));

        Assert.DoesNotContain(plain, l => l.Contains("e.g.", StringComparison.Ordinal));
    }
}
