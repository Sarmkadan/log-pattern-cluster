// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster.Tests;

public class ReportWriterSanitizeTests
{
    private static TemplateSnapshot Snap(string source, long total, params Template[] templates) =>
        new(source, DateTimeOffset.UnixEpoch, total, templates);

    private static Template Tmpl(string pattern, long count, params string[] samples) =>
        new(Template.IdFor(pattern), pattern, count, samples);

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n');

    [Fact]
    public void Printable_EscapesEscAndBell()
    {
        Assert.Equal("a\\x1B[2Jb\\x07", ReportWriter.Printable("a\u001b[2Jb\u0007", 100));
    }

    [Fact]
    public void Printable_EscapesLineBreaks()
    {
        Assert.Equal("x\\x0D\\x0Ay", ReportWriter.Printable("x\r\ny", 100));
    }

    [Fact]
    public void Printable_TabBecomesSpace()
    {
        Assert.Equal("a b", ReportWriter.Printable("a\tb", 100));
    }

    [Fact]
    public void Printable_KeepsUnicodeText()
    {
        var text = "пользователь 用户 \U0001F600";

        Assert.Same(text, ReportWriter.Printable(text, 100));
    }

    [Fact]
    public void Printable_TruncatesWithEllipsis()
    {
        var result = ReportWriter.Printable(new string('a', 5000), 240);

        Assert.Equal(243, result.Length);
        Assert.EndsWith("...", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Printable_DoesNotSplitSurrogatePair()
    {
        var result = ReportWriter.Printable(new string('a', 239) + "\U0001F600" + "b", 240);

        Assert.Equal(new string('a', 239) + "...", result);
        for (var i = 0; i < result.Length; i++)
        {
            if (char.IsHighSurrogate(result[i]))
            {
                Assert.True(i + 1 < result.Length && char.IsLowSurrogate(result[i + 1]));
                i++;
            }
            else
            {
                Assert.False(char.IsLowSurrogate(result[i]));
            }
        }
    }

    [Fact]
    public void WriteTop_PatternWithEscapeIsNeutralised()
    {
        var pattern = "evil \u001b[2J <*>";
        using var output = new StringWriter();

        ReportWriter.WriteTop(output, Snap("s", 10, Tmpl(pattern, 10)), 10);

        var text = output.ToString();
        Assert.DoesNotContain('\u001b', text);
        Assert.Contains(@"\x1B[2J", text, StringComparison.Ordinal);
    }

    [Fact]
    public void WriteDiff_SampleCannotForgeRows()
    {
        var change = new TemplateChange(ChangeKind.New, Tmpl("login <*>", 5, "x\nNEW (99)\u001b]0;t\u0007"), 0, 5, double.PositiveInfinity);
        var report = new TemplateDiffReport([change], [], []);
        using var output = new StringWriter();

        ReportWriter.WriteDiff(output, report, Snap("before", 100), Snap("after", 100));

        var text = output.ToString();
        Assert.Single(Lines(text), line => line.StartsWith("NEW (", StringComparison.Ordinal));
        Assert.DoesNotContain('\u001b', text);
        Assert.DoesNotContain('\u0007', text);
    }

    [Fact]
    public void WriteDiff_LongSampleIsTruncated()
    {
        var change = new TemplateChange(ChangeKind.New, Tmpl("login <*>", 5, new string('x', 60_000)), 0, 5, double.PositiveInfinity);
        var report = new TemplateDiffReport([change], [], []);
        using var output = new StringWriter();

        ReportWriter.WriteDiff(output, report, Snap("before", 100), Snap("after", 100));

        var sampleLine = Assert.Single(Lines(output.ToString()), line => line.StartsWith("            e.g. ", StringComparison.Ordinal));
        Assert.True(sampleLine.Length < 300, $"sample line is {sampleLine.Length} chars");
    }
}
