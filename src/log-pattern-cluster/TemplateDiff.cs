// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster;

/// <summary>Kind of change detected between two snapshots.</summary>
public enum ChangeKind
{
    /// <summary>Template only exists in the later snapshot.</summary>
    New,

    /// <summary>Template only exists in the earlier snapshot.</summary>
    Vanished,

    /// <summary>Template's share of all lines grew by at least the requested ratio.</summary>
    Spiking,
}

/// <summary>One changed template.</summary>
/// <param name="Kind">Change kind.</param>
/// <param name="Template">The template (taken from the later snapshot when present).</param>
/// <param name="BeforeCount">Occurrences in the earlier snapshot.</param>
/// <param name="AfterCount">Occurrences in the later snapshot.</param>
/// <param name="Ratio">Growth of the normalised rate (after share / before share); infinity for new templates, zero for vanished ones.</param>
public sealed record TemplateChange(ChangeKind Kind, Template Template, long BeforeCount, long AfterCount, double Ratio);

/// <summary>Result of comparing two snapshots.</summary>
public sealed record TemplateDiffReport(
    IReadOnlyList<TemplateChange> New,
    IReadOnlyList<TemplateChange> Vanished,
    IReadOnlyList<TemplateChange> Spiking)
{
    /// <summary>True when nothing changed.</summary>
    public bool IsEmpty => New.Count == 0 && Vanished.Count == 0 && Spiking.Count == 0;
}

/// <summary>Compares template frequencies between two snapshots, normalising by total line counts.</summary>
public static class TemplateDiff
{
    /// <summary>Computes new, vanished and spiking templates.</summary>
    /// <param name="before">Earlier snapshot (for example the previous deploy).</param>
    /// <param name="after">Later snapshot.</param>
    /// <param name="minRatio">Minimum growth of a template's share to count as spiking; must be greater than 1.</param>
    /// <param name="minCount">Templates with fewer occurrences than this in the relevant snapshot are ignored as noise.</param>
    public static TemplateDiffReport Compute(TemplateSnapshot before, TemplateSnapshot after, double minRatio = 3, long minCount = 1)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (!(minRatio > 1))
        {
            throw new ArgumentOutOfRangeException(nameof(minRatio), minRatio, "minRatio must be greater than 1.");
        }

        var beforeMap = Aggregate(before.Templates);
        var afterMap = Aggregate(after.Templates);
        var beforeTotal = Math.Max(1, before.TotalLines);
        var afterTotal = Math.Max(1, after.TotalLines);

        var added = new List<TemplateChange>();
        var spiking = new List<TemplateChange>();
        foreach (var (pattern, template) in afterMap)
        {
            if (template.Count < minCount)
            {
                continue;
            }

            if (!beforeMap.TryGetValue(pattern, out var old))
            {
                added.Add(new TemplateChange(ChangeKind.New, template, 0, template.Count, double.PositiveInfinity));
                continue;
            }

            var ratio = ((double)template.Count / afterTotal) / ((double)old.Count / beforeTotal);
            if (ratio >= minRatio)
            {
                spiking.Add(new TemplateChange(ChangeKind.Spiking, template, old.Count, template.Count, ratio));
            }
        }

        var vanished = beforeMap
            .Where(kv => kv.Value.Count >= minCount && !afterMap.ContainsKey(kv.Key))
            .Select(kv => new TemplateChange(ChangeKind.Vanished, kv.Value, kv.Value.Count, 0, 0))
            .OrderByDescending(c => c.BeforeCount)
            .ToList();

        return new TemplateDiffReport(
            added.OrderByDescending(c => c.AfterCount).ThenBy(c => c.Template.Pattern, StringComparer.Ordinal).ToList(),
            vanished,
            spiking.OrderByDescending(c => c.Ratio).ThenBy(c => c.Template.Pattern, StringComparer.Ordinal).ToList());
    }

    private static Dictionary<string, Template> Aggregate(IEnumerable<Template> templates)
    {
        var map = new Dictionary<string, Template>(StringComparer.Ordinal);
        foreach (var t in templates)
        {
            map[t.Pattern] = map.TryGetValue(t.Pattern, out var existing)
                ? existing with { Count = existing.Count + t.Count }
                : t;
        }

        return map;
    }
}
