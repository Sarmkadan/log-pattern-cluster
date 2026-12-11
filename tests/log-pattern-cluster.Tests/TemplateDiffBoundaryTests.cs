// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster.Tests;

public class TemplateDiffBoundaryTests
{
    private const double RatioTolerance = 1e-9;

    private static TemplateSnapshot Snap(long total, params (string Pattern, long Count)[] templates) =>
        new("s", DateTimeOffset.UnixEpoch, total, templates.Select(t => new Template(Template.IdFor(t.Pattern), t.Pattern, t.Count, [])).ToList());

    [Fact]
    public void Spiking_ExactlyAtMinRatioIsIncluded()
    {
        // 100-line snapshots would give 0.3 / 0.1 = 2.9999999999999996 in double, so use totals whose shares are exact.
        var before = Snap(64, ("X", 8), ("other", 56));
        var after = Snap(64, ("X", 24), ("other", 40));

        var report = TemplateDiff.Compute(before, after, minRatio: 3);

        var spike = Assert.Single(report.Spiking);
        Assert.Equal("X", spike.Template.Pattern);
        Assert.InRange(spike.Ratio, 3.0 - RatioTolerance, 3.0 + RatioTolerance);
    }

    [Fact]
    public void Spiking_JustBelowMinRatioExcluded()
    {
        var before = Snap(100, ("X", 10), ("other", 90));
        var after = Snap(100, ("X", 29), ("other", 71));

        var report = TemplateDiff.Compute(before, after, minRatio: 3);

        Assert.Empty(report.Spiking);
    }

    [Fact]
    public void Spiking_NormalisationCanHideAbsoluteGrowth()
    {
        // Count grows 10 -> 100, but traffic grows 100 -> 1000: the share stays at 10%.
        var before = Snap(100, ("X", 10), ("other", 90));
        var after = Snap(1000, ("X", 100), ("other", 900));

        var report = TemplateDiff.Compute(before, after, minRatio: 1.5);

        Assert.Empty(report.Spiking);
    }

    [Fact]
    public void Spiking_AbsoluteDecreaseCanStillBeASpikeWhenShareGrows()
    {
        // Count falls 100 -> 20, but traffic falls 1000 -> 100: the share doubles from 10% to 20%.
        var before = Snap(1000, ("X", 100), ("other", 900));
        var after = Snap(100, ("X", 20), ("other", 80));

        var report = TemplateDiff.Compute(before, after, minRatio: 1.5);

        var spike = Assert.Single(report.Spiking);
        Assert.Equal("X", spike.Template.Pattern);
        Assert.Equal(100, spike.BeforeCount);
        Assert.Equal(20, spike.AfterCount);
        Assert.InRange(spike.Ratio, 2.0 - RatioTolerance, 2.0 + RatioTolerance);
    }

    [Fact]
    public void Compute_DuplicatePatternsInOneSnapshotAreSummed()
    {
        var before = Snap(100, ("X", 10), ("other", 90));
        var after = new TemplateSnapshot(
            "s",
            DateTimeOffset.UnixEpoch,
            100,
            [
                new Template("id-first", "X", 8, []),
                new Template("id-second", "X", 12, []),
                new Template(Template.IdFor("other"), "other", 80, []),
            ]);

        var report = TemplateDiff.Compute(before, after, minRatio: 1.5);

        Assert.Empty(report.New);
        Assert.Empty(report.Vanished);
        var spike = Assert.Single(report.Spiking);
        Assert.Equal("X", spike.Template.Pattern);
        Assert.Equal(10, spike.BeforeCount);
        Assert.Equal(20, spike.AfterCount);
        Assert.InRange(spike.Ratio, 2.0 - RatioTolerance, 2.0 + RatioTolerance);
    }

    [Fact]
    public void Compute_ZeroTotalLinesDoesNotDivideByZero()
    {
        var before = Snap(0, ("a", 5));
        var after = Snap(0, ("a", 50), ("b", 3));

        var report = TemplateDiff.Compute(before, after, minRatio: 3);

        var spike = Assert.Single(report.Spiking);
        Assert.True(double.IsFinite(spike.Ratio), $"Spiking ratio for 'a' must be finite, was {spike.Ratio}.");
        var added = Assert.Single(report.New);
        Assert.Equal("b", added.Template.Pattern);
        Assert.Equal(double.PositiveInfinity, added.Ratio);
        Assert.Empty(report.Vanished);
    }

    [Fact]
    public void Compute_MinCountAppliesToAfterForNewAndBeforeForVanished()
    {
        // Count 1 is below minCount 2 on both sides, so neither the new nor the vanished template is reported.
        var noise = TemplateDiff.Compute(Snap(100, ("gone", 1), ("keep", 99)), Snap(100, ("fresh", 1), ("keep", 99)), minRatio: 3, minCount: 2);
        Assert.True(noise.IsEmpty, "Templates below minCount must be ignored in both directions.");

        // Count 2 meets minCount 2 on both sides, so both are reported.
        var signal = TemplateDiff.Compute(Snap(100, ("gone", 2), ("keep", 98)), Snap(100, ("fresh", 2), ("keep", 98)), minRatio: 3, minCount: 2);
        Assert.Equal("fresh", Assert.Single(signal.New).Template.Pattern);
        Assert.Equal("gone", Assert.Single(signal.Vanished).Template.Pattern);
        Assert.Empty(signal.Spiking);
    }

    [Fact]
    public void Spiking_MinCountIsCheckedOnAfterOnly()
    {
        // Before count 1 is below minCount 2, but spiking only applies minCount to the after side, so this still spikes.
        var before = Snap(100, ("X", 1), ("other", 99));
        var after = Snap(100, ("X", 5), ("other", 95));

        var report = TemplateDiff.Compute(before, after, minRatio: 3, minCount: 2);

        var spike = Assert.Single(report.Spiking);
        Assert.Equal("X", spike.Template.Pattern);
        Assert.Equal(1, spike.BeforeCount);
        Assert.Equal(5, spike.AfterCount);
    }

    [Fact]
    public void Compute_EmptySnapshotsAreEmptyReport()
    {
        var report = TemplateDiff.Compute(Snap(0), Snap(0));

        Assert.True(report.IsEmpty);
    }

    [Fact]
    public void Compute_NewTemplatesCarryInfinityAndVanishedZeroRatio()
    {
        var before = Snap(100, ("gone", 5), ("keep", 95));
        var after = Snap(100, ("fresh", 5), ("keep", 95));

        var report = TemplateDiff.Compute(before, after);

        var added = Assert.Single(report.New);
        Assert.Equal(double.PositiveInfinity, added.Ratio);
        Assert.Equal(0, added.BeforeCount);
        Assert.Equal(5, added.AfterCount);

        var removed = Assert.Single(report.Vanished);
        Assert.Equal(0, removed.Ratio);
        Assert.Equal(5, removed.BeforeCount);
        Assert.Equal(0, removed.AfterCount);
    }

    [Fact]
    public void Compute_PatternComparisonIsCaseAndWhitespaceSensitive()
    {
        var before = Snap(100, ("A b", 10), ("other", 90));

        var caseChanged = TemplateDiff.Compute(before, Snap(100, ("a b", 10), ("other", 90)));
        Assert.Equal("a b", Assert.Single(caseChanged.New).Template.Pattern);
        Assert.Equal("A b", Assert.Single(caseChanged.Vanished).Template.Pattern);
        Assert.Empty(caseChanged.Spiking);

        var spaceChanged = TemplateDiff.Compute(before, Snap(100, ("A  b", 10), ("other", 90)));
        Assert.Equal("A  b", Assert.Single(spaceChanged.New).Template.Pattern);
        Assert.Equal("A b", Assert.Single(spaceChanged.Vanished).Template.Pattern);
        Assert.Empty(spaceChanged.Spiking);
    }
}
