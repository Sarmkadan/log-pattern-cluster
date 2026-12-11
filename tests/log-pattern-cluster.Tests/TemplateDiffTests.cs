// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster.Tests;

public class TemplateDiffTests
{
    private static TemplateSnapshot Snap(long total, params (string Pattern, long Count)[] templates) =>
        new("s", DateTimeOffset.UnixEpoch, total, templates.Select(t => new Template(Template.IdFor(t.Pattern), t.Pattern, t.Count, [])).ToList());

    [Fact]
    public void Compute_FindsNewVanishedAndSpiking()
    {
        var before = Snap(1000, ("a", 900), ("b", 90), ("old", 10));
        var after = Snap(1000, ("a", 600), ("b", 300), ("fresh", 100));

        var report = TemplateDiff.Compute(before, after, minRatio: 3);

        Assert.Equal("fresh", Assert.Single(report.New).Template.Pattern);
        Assert.Equal("old", Assert.Single(report.Vanished).Template.Pattern);
        var spike = Assert.Single(report.Spiking);
        Assert.Equal("b", spike.Template.Pattern);
        Assert.Equal(300.0 / 90, spike.Ratio, 6);
    }

    [Fact]
    public void Compute_NormalisesByTotalLines()
    {
        // Twice the traffic with twice the occurrences is not a spike.
        var report = TemplateDiff.Compute(Snap(100, ("a", 10)), Snap(1000, ("a", 100)), 1.5);
        Assert.True(report.IsEmpty);
    }

    [Fact]
    public void Compute_MinCountFiltersNoise()
    {
        var report = TemplateDiff.Compute(Snap(100, ("a", 100)), Snap(100, ("a", 98), ("rare", 2)), 3, minCount: 5);
        Assert.Empty(report.New);
    }

    [Fact]
    public void Compute_RejectsRatioNotAboveOne()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TemplateDiff.Compute(Snap(1), Snap(1), 1));
    }

    [Fact]
    public void Compute_EndToEndOnSyntheticDeploy()
    {
        var before = SyntheticCorpus.Mine(SyntheticCorpus.Login(1000).Concat(SyntheticCorpus.CacheMiss(20)));
        var after = SyntheticCorpus.Mine(SyntheticCorpus.Login(1000, 5).Concat(SyntheticCorpus.CacheMiss(200, 6)).Concat(SyntheticCorpus.Errors(40)));

        var report = TemplateDiff.Compute(before, after, 3);

        Assert.Equal("ERROR payment gateway timeout after <NUM> retries", Assert.Single(report.New).Template.Pattern);
        Assert.Equal("cache miss for key <*> on shard <HEX>", Assert.Single(report.Spiking).Template.Pattern);
        Assert.Empty(report.Vanished);
    }

    [Fact]
    public void Compute_FoldsSpecificTemplateIntoWildcardTemplate()
    {
        var before = Snap(1000, ("cache miss for key users on shard <HEX>", 10), ("other", 990));
        var after = Snap(1000, ("cache miss for key <*> on shard <HEX>", 100), ("other", 900));

        var report = TemplateDiff.Compute(before, after, 3);

        Assert.Empty(report.New);
        Assert.Empty(report.Vanished);
        var spike = Assert.Single(report.Spiking);
        Assert.Equal("cache miss for key <*> on shard <HEX>", spike.Template.Pattern);
        Assert.Equal(10, spike.BeforeCount);
        Assert.Equal(100, spike.AfterCount);
        Assert.Equal(10, spike.Ratio, 6);
    }

    [Fact]
    public void Compute_FoldsWildcardTemplateInBeforeSnapshotToo()
    {
        var before = Snap(1000, ("cache miss for key <*> on shard <HEX>", 100), ("other", 900));
        var after = Snap(1000, ("cache miss for key users on shard <HEX>", 10), ("other", 990));

        var report = TemplateDiff.Compute(before, after, 3);

        Assert.True(report.IsEmpty);
    }

    [Fact]
    public void Compute_FoldsSeveralSpecificTemplatesIntoOneGeneralTemplate()
    {
        var before = Snap(1000, ("cache miss for key users on shard <HEX>", 5), ("cache miss for key orders on shard <HEX>", 5), ("other", 990));
        var after = Snap(1000, ("cache miss for key <*> on shard <HEX>", 10), ("other", 990));

        // Both sides fold to 10 lines of the same shape, so the share is unchanged and nothing is reported.
        var report = TemplateDiff.Compute(before, after, 3);

        Assert.True(report.IsEmpty);
    }

    [Fact]
    public void Compute_SeveralSpecificTemplatesFoldIntoOneSpike()
    {
        var before = Snap(1000, ("cache miss for key users on shard <HEX>", 5), ("cache miss for key orders on shard <HEX>", 5), ("other", 990));
        var after = Snap(1000, ("cache miss for key <*> on shard <HEX>", 100), ("other", 900));

        var report = TemplateDiff.Compute(before, after, 3);

        Assert.Empty(report.New);
        Assert.Empty(report.Vanished);
        var spike = Assert.Single(report.Spiking);
        Assert.Equal(10, spike.BeforeCount);
        Assert.Equal(100, spike.AfterCount);
    }

    [Fact]
    public void Compute_FoldsSpecificTemplateIntoExactGeneralMatch()
    {
        // The specific 'users' template has no counterpart of its own; it belongs to the wildcard template both runs share.
        var before = Snap(1000, ("cache miss for key <*> on shard <HEX>", 50), ("cache miss for key users on shard <HEX>", 10), ("other", 940));
        var after = Snap(1000, ("cache miss for key <*> on shard <HEX>", 60), ("other", 940));

        var report = TemplateDiff.Compute(before, after, 3);

        Assert.True(report.IsEmpty);
    }

    [Fact]
    public void Compute_RequiresSameTokenCount()
    {
        var before = Snap(100, ("cache miss for key users", 10), ("other", 90));
        var after = Snap(100, ("cache miss for key <*> on shard <HEX>", 10), ("other", 90));

        var report = TemplateDiff.Compute(before, after, 3);

        Assert.Equal("cache miss for key <*> on shard <HEX>", Assert.Single(report.New).Template.Pattern);
        Assert.Equal("cache miss for key users", Assert.Single(report.Vanished).Template.Pattern);
    }

    [Fact]
    public void Compute_RequiresEveryNonWildcardPositionToMatch()
    {
        var before = Snap(100, ("cache miss for key users on shard <HEX>", 10), ("other", 90));
        var after = Snap(100, ("cache hit for key <*> on shard <HEX>", 10), ("other", 90));

        var report = TemplateDiff.Compute(before, after, 3);

        Assert.Equal("cache hit for key <*> on shard <HEX>", Assert.Single(report.New).Template.Pattern);
        Assert.Equal("cache miss for key users on shard <HEX>", Assert.Single(report.Vanished).Template.Pattern);
    }

    [Fact]
    public void Compute_FoldsManySpecificTemplates()
    {
        // 300 distinct one-line templates each fold into the single wildcard template; shares are unchanged.
        var before = Enumerable.Range(0, 300).Select(i => ($"user{i} logged in", 1L)).Append(("other", 700L));
        var after = new[] { ("<*> logged in", 300L), ("other", 700L) };

        var report = TemplateDiff.Compute(Snap(1000, before.ToArray()), Snap(1000, after), 3);

        Assert.True(report.IsEmpty);
    }

    [Fact]
    public void Compute_EndToEndFoldsTokenThatLowVolumeLeftUnmerged()
    {
        // Three lines are too few for Drain to merge the key with a sibling, so the specific token stays literal.
        var lowVolume = new[]
        {
            "cache miss for key users on shard 0x1",
            "cache miss for key users on shard 0x2",
            "cache miss for key users on shard 0x3",
        };
        var before = SyntheticCorpus.Mine(SyntheticCorpus.Login(1000).Concat(lowVolume));
        var after = SyntheticCorpus.Mine(SyntheticCorpus.Login(1000, 5).Concat(SyntheticCorpus.CacheMiss(200, 6)));

        var report = TemplateDiff.Compute(before, after, 3);

        Assert.Empty(report.New);
        Assert.Empty(report.Vanished);
        var spike = Assert.Single(report.Spiking);
        Assert.Equal("cache miss for key <*> on shard <HEX>", spike.Template.Pattern);
        Assert.Equal(3, spike.BeforeCount);
    }

    [Fact]
    public void Compute_VanishedTiesAreOrderedByPattern()
    {
        var forward = Snap(100, ("B", 5), ("A", 5));
        var reversed = Snap(100, ("A", 5), ("B", 5));
        var mixedCase = Snap(100, ("delta", 5), ("Zulu", 5), ("beta", 5), ("Alpha", 5));
        var mixedCaseReversed = Snap(100, ("Alpha", 5), ("beta", 5), ("Zulu", 5), ("delta", 5));
        var empty = Snap(100);

        var fromForward = TemplateDiff.Compute(forward, empty).Vanished.Select(c => c.Template.Pattern).ToList();
        var fromReversed = TemplateDiff.Compute(reversed, empty).Vanished.Select(c => c.Template.Pattern).ToList();
        Assert.Equal(fromForward, fromReversed);
        Assert.Equal(new List<string> { "A", "B" }, fromForward);

        var mixedForward = TemplateDiff.Compute(mixedCase, empty).Vanished.Select(c => c.Template.Pattern).ToList();
        var mixedBackward = TemplateDiff.Compute(mixedCaseReversed, empty).Vanished.Select(c => c.Template.Pattern).ToList();
        Assert.Equal(mixedForward, mixedBackward);
        Assert.Equal(mixedForward.Order(StringComparer.Ordinal), mixedForward);
    }

    [Fact]
    public void Compute_ResultIsIndependentOfInputOrder()
    {
        var rng = new Random(42);
        var items = Enumerable.Range(0, 50)
            .Select(i => ($"event kind{i:D2} occurred", (long)rng.Next(0, 20), (long)rng.Next(0, 20)))
            .ToList();

        var before = items.Where(t => t.Item2 > 0).Select(t => (t.Item1, t.Item2)).ToList();
        var after = items.Where(t => t.Item3 > 0).Select(t => (t.Item1, t.Item3)).ToList();
        var beforeTotal = before.Sum(t => t.Item2);
        var afterTotal = after.Sum(t => t.Item2);

        var baseline = Describe(TemplateDiff.Compute(Snap(beforeTotal, before.ToArray()), Snap(afterTotal, after.ToArray())));
        Assert.NotEmpty(baseline);

        for (var permutation = 0; permutation < 5; permutation++)
        {
            Shuffle(before, rng);
            Shuffle(after, rng);

            var report = TemplateDiff.Compute(Snap(beforeTotal, before.ToArray()), Snap(afterTotal, after.ToArray()));
            Assert.Equal(baseline, Describe(report));
        }
    }

    private static List<string> Describe(TemplateDiffReport report) =>
        report.New.Concat(report.Vanished).Concat(report.Spiking)
            .Select(c => $"{c.Kind}|{c.Template.Pattern}|{c.BeforeCount}|{c.AfterCount}")
            .ToList();

    private static void Shuffle<T>(List<T> list, Random rng)
    {
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
