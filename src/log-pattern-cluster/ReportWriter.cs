// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Globalization;
using System.Text;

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
            output.WriteLine(Invariant($"{t.Count,10} {100.0 * t.Count / total,6:F2}%  {t.Id,-12}  {Printable(t.Pattern, 500)}"));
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
            output.WriteLine(Printable(format(change), 600));
            if (change.Template.Samples.Count > 0)
            {
                output.WriteLine($"            e.g. {Printable(change.Template.Samples[0], 240)}");
            }
        }
    }

    /// <summary>
    /// Makes log-derived text safe to print on a terminal. Control characters (ESC, CR, LF, DEL, C1) and
    /// U+2028/U+2029 become <c>\xNN</c> or <c>\uNNNN</c> escapes, a tab becomes one space, and output is cut
    /// after <paramref name="maxChars"/> characters (never inside a surrogate pair) and followed by <c>...</c>.
    /// Text that needs no change and fits is returned as the same instance.
    /// </summary>
    internal static string Printable(string value, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentOutOfRangeException.ThrowIfNegative(maxChars);

        if (value.Length <= maxChars && !NeedsEscape(value))
        {
            return value;
        }

        var builder = new StringBuilder(Math.Min(value.Length, maxChars) + 3);
        var truncated = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                if (builder.Length + 2 > maxChars)
                {
                    truncated = true;
                    break;
                }

                builder.Append(c).Append(value[i + 1]);
                i++;
                continue;
            }

            var escape = EscapeOf(c);
            var width = escape?.Length ?? 1;
            if (builder.Length + width > maxChars)
            {
                truncated = true;
                break;
            }

            if (escape is null)
            {
                builder.Append(c);
            }
            else
            {
                builder.Append(escape);
            }
        }

        if (truncated)
        {
            builder.Append("...");
        }

        return builder.ToString();
    }

    private static bool NeedsEscape(string value)
    {
        foreach (var c in value)
        {
            if (c is '\t' or '\u2028' or '\u2029' || char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns the printable replacement for a character, or null when it is printed as is.</summary>
    private static string? EscapeOf(char c) => c switch
    {
        '\t' => " ",
        '\u2028' => @"\u2028",
        '\u2029' => @"\u2029",
        _ when char.IsControl(c) => $"\\x{(int)c:X2}",
        _ => null,
    };

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);
}
