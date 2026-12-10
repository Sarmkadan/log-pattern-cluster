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
    /// <summary>
    /// Computes new, vanished and spiking templates. Templates with identical patterns are matched first; the
    /// remaining ones are matched when they have the same token count and every position is equal or a wildcard
    /// in either pattern, and their counts are folded into the more general of the two.
    /// </summary>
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
        var vanished = new List<TemplateChange>();
        foreach (var group in MatchGroups(beforeMap, afterMap))
        {
            if (!group.HasBefore)
            {
                if (group.After >= minCount)
                {
                    added.Add(new TemplateChange(ChangeKind.New, group.Template with { Count = group.After }, 0, group.After, double.PositiveInfinity));
                }

                continue;
            }

            if (!group.HasAfter)
            {
                if (group.Before >= minCount)
                {
                    vanished.Add(new TemplateChange(ChangeKind.Vanished, group.Template with { Count = group.Before }, group.Before, 0, 0));
                }

                continue;
            }

            if (group.After < minCount)
            {
                continue;
            }

            var ratio = ((double)group.After / afterTotal) / ((double)group.Before / beforeTotal);
            if (ratio >= minRatio)
            {
                spiking.Add(new TemplateChange(ChangeKind.Spiking, group.Template with { Count = group.After }, group.Before, group.After, ratio));
            }
        }

        return new TemplateDiffReport(
            added.OrderByDescending(c => c.AfterCount).ThenBy(c => c.Template.Pattern, StringComparer.Ordinal).ToList(),
            vanished.OrderByDescending(c => c.BeforeCount).ThenBy(c => c.Template.Pattern, StringComparer.Ordinal).ToList(),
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

    /// <summary>
    /// Groups templates that describe the same messages. Exact pattern matches are hubs. A template present on one
    /// side only is attached to the most general compatible hub: first an after-only template (paired with a
    /// before-only one), then an exact match, then, for after-only templates, an exact match as well. Each attached
    /// template is compatible with its hub, so the joined pattern is well defined without comparing members to each other.
    /// </summary>
    private static List<Group> MatchGroups(Dictionary<string, Template> beforeMap, Dictionary<string, Template> afterMap)
    {
        var exact = new PatternIndex();
        var onlyBefore = new List<Entry>();
        var onlyAfter = new List<Entry>();
        var all = new List<Entry>();
        foreach (var (pattern, before) in beforeMap)
        {
            var entry = new Entry(before, afterMap.GetValueOrDefault(pattern));
            all.Add(entry);
            if (entry.After is null)
            {
                onlyBefore.Add(entry);
            }
            else
            {
                exact.Add(entry);
            }
        }

        foreach (var (pattern, after) in afterMap)
        {
            if (!beforeMap.ContainsKey(pattern))
            {
                var entry = new Entry(null, after);
                all.Add(entry);
                onlyAfter.Add(entry);
            }
        }

        var afterHubs = new PatternIndex();
        foreach (var entry in onlyAfter)
        {
            afterHubs.Add(entry);
        }

        var unattached = new List<Entry>();
        foreach (var entry in onlyBefore)
        {
            var hub = afterHubs.Best(entry);
            if (hub is null)
            {
                unattached.Add(entry);
            }
            else
            {
                Attach(entry, hub);
            }
        }

        foreach (var entry in unattached)
        {
            var hub = exact.Best(entry);
            if (hub is not null)
            {
                Attach(entry, hub);
            }
        }

        foreach (var entry in onlyAfter.Where(e => e.Members.Count == 0))
        {
            var hub = exact.Best(entry);
            if (hub is not null)
            {
                Attach(entry, hub);
            }
        }

        var byPattern = new Dictionary<string, Group>(StringComparer.Ordinal);
        foreach (var hub in all.Where(e => e.Hub is null))
        {
            var group = Fold(hub);
            byPattern[group.Template.Pattern] = byPattern.TryGetValue(group.Template.Pattern, out var existing)
                ? Merge(existing, group)
                : group;
        }

        return byPattern.Values.ToList();
    }

    private static void Attach(Entry member, Entry hub)
    {
        member.Hub = hub;
        hub.Members.Add(member);
    }

    private static Group Fold(Entry hub)
    {
        var tokens = (string[])hub.Tokens.Clone();
        var group = new Group(hub.After ?? hub.Before!, 0, 0, false, false);
        foreach (var entry in Enumerable.Repeat(hub, 1).Concat(hub.Members))
        {
            if (entry is { Before: { } before })
            {
                group = group with { Before = group.Before + before.Count, HasBefore = true };
            }

            if (entry is { After: { } after })
            {
                group = group with { After = group.After + after.Count, HasAfter = true };
            }

            for (var i = 0; i < tokens.Length; i++)
            {
                if (entry.Tokens[i] == DrainTree.Wildcard)
                {
                    tokens[i] = DrainTree.Wildcard;
                }
            }
        }

        var pattern = string.Join(' ', tokens);
        return group with { Template = group.Template with { Id = Template.IdFor(pattern), Pattern = pattern } };
    }

    private static Group Merge(Group first, Group second) => first with
    {
        Before = first.Before + second.Before,
        After = first.After + second.After,
        HasBefore = first.HasBefore || second.HasBefore,
        HasAfter = first.HasAfter || second.HasAfter,
        Template = first.HasAfter || !second.HasAfter ? first.Template : second.Template,
    };

    private static bool Compatible(string[] a, string[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] != DrainTree.Wildcard && b[i] != DrainTree.Wildcard && !string.Equals(a[i], b[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record Group(Template Template, long Before, long After, bool HasBefore, bool HasAfter);

    /// <summary>One template from a snapshot, possibly paired with the same pattern from the other side.</summary>
    private sealed class Entry(Template? before, Template? after)
    {
        public Template? Before { get; } = before;

        public Template? After { get; } = after;

        public string Pattern { get; } = (after ?? before)!.Pattern;

        public string[] Tokens { get; } = (after ?? before)!.Pattern.Split(' ');

        public Entry? Hub { get; set; }

        public List<Entry> Members { get; } = [];

        public long Count => (Before?.Count ?? 0) + (After?.Count ?? 0);

        public int Wildcards => Tokens.Count(t => t == DrainTree.Wildcard);
    }

    /// <summary>Finds compatible entries, bucketed by token count and by the first non-wildcard token of the query.</summary>
    private sealed class PatternIndex
    {
        private readonly Dictionary<int, List<Entry>> _byLength = [];
        private readonly Dictionary<(int Length, int Position, string Token), List<Entry>> _byToken = [];
        private readonly Dictionary<(int Length, int Position), List<Entry>> _wildcardAt = [];

        public void Add(Entry entry)
        {
            var length = entry.Tokens.Length;
            Bucket(_byLength, length).Add(entry);
            for (var i = 0; i < length; i++)
            {
                var token = entry.Tokens[i];
                if (token == DrainTree.Wildcard)
                {
                    Bucket(_wildcardAt, (length, i)).Add(entry);
                }
                else
                {
                    Bucket(_byToken, (length, i, token)).Add(entry);
                }
            }
        }

        /// <summary>
        /// Returns the most general compatible entry, then the one with the largest count. A compatible entry must
        /// equal the query's first non-wildcard token at that position or have a wildcard there, so only those two buckets are read.
        /// </summary>
        public Entry? Best(Entry query)
        {
            var tokens = query.Tokens;
            var length = tokens.Length;
            var pivot = Array.FindIndex(tokens, t => t != DrainTree.Wildcard);
            var candidates = pivot < 0
                ? _byLength.GetValueOrDefault(length) ?? []
                : Concat(
                    _byToken.GetValueOrDefault((length, pivot, tokens[pivot])),
                    _wildcardAt.GetValueOrDefault((length, pivot)));

            Entry? best = null;
            foreach (var candidate in candidates)
            {
                if (!Compatible(candidate.Tokens, tokens))
                {
                    continue;
                }

                if (best is null
                    || candidate.Wildcards > best.Wildcards
                    || (candidate.Wildcards == best.Wildcards && candidate.Count > best.Count)
                    || (candidate.Wildcards == best.Wildcards && candidate.Count == best.Count
                        && string.CompareOrdinal(candidate.Pattern, best.Pattern) < 0))
                {
                    best = candidate;
                }
            }

            return best;
        }

        private static List<Entry> Bucket<TKey>(Dictionary<TKey, List<Entry>> map, TKey key) where TKey : notnull
        {
            if (!map.TryGetValue(key, out var list))
            {
                list = [];
                map[key] = list;
            }

            return list;
        }

        private static IEnumerable<Entry> Concat(List<Entry>? first, List<Entry>? second) =>
            (first ?? []).Concat(second ?? []);
    }
}
