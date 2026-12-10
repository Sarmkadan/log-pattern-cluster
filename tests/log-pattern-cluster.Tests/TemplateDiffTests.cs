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
}
