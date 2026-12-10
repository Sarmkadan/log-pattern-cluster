// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Globalization;

namespace LogPatternCluster;

/// <summary>Renders templates and diffs as plain text tables.</summary>
public static class ReportWriter
{
    /// <summary>Writes the <paramref name="top"/> most frequent templates.</summary>
    public static void WriteTop(TextWriter output, TemplateSnapshot snapshot, int top)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(snapshot);
        output.WriteLine(Invariant($"{snapshot.TotalLines} lines, {snapshot.Templates.Count} templates"));
        output.WriteLine(Invariant($"{"COUNT",10} {"SHARE",7}  {"ID",-12}  PATTERN"));
        var total = Math.Max(1, snapshot.TotalLines);
        foreach (var t in snapshot.Templates.Take(top))
        {
            output.WriteLine(Invariant($"{t.Count,10} {100.0 * t.Count / total,6:F2}%  {t.Id,-12}  {t.Pattern}"));
        }
    }

    /// <summary>Writes a diff report grouped into new, spiking and vanished sections.</summary>
    public static void WriteDiff(TextWriter output, TemplateDiffReport report, TemplateSnapshot before, TemplateSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        output.WriteLine(Invariant($"before: {before.TotalLines} lines, {before.Templates.Count} templates ({before.Source})"));
        output.WriteLine(Invariant($"after:  {after.TotalLines} lines, {after.Templates.Count} templates ({after.Source})"));
        if (report.IsEmpty)
        {
            output.WriteLine("No new, vanished or spiking templates.");
            return;
        }

        Section(output, "NEW", report.New, c => Invariant($"{c.AfterCount,10}  {c.Template.Id,-12}  {c.Template.Pattern}"));
        Section(output, "SPIKING", report.Spiking, c => Invariant($"{c.BeforeCount,10} -> {c.AfterCount,-10} x{c.Ratio,-7:F1}  {c.Template.Id,-12}  {c.Template.Pattern}"));
        Section(output, "VANISHED", report.Vanished, c => Invariant($"{c.BeforeCount,10}  {c.Template.Id,-12}  {c.Template.Pattern}"));
    }

    private static void Section(TextWriter output, string title, IReadOnlyList<TemplateChange> changes, Func<TemplateChange, string> format)
    {
        if (changes.Count == 0)
        {
            return;
        }

        output.WriteLine();
        output.WriteLine(Invariant($"{title} ({changes.Count})"));
        foreach (var change in changes)
        {
            output.WriteLine(format(change));
            if (change.Template.Samples.Count > 0)
            {
                output.WriteLine($"            e.g. {change.Template.Samples[0]}");
            }
        }
    }

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);
}
