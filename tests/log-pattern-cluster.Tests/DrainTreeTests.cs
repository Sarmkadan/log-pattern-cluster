// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster.Tests;

public class DrainTreeTests
{
    [Fact]
    public void Add_SimilarLinesMergeIntoWildcardTemplate()
    {
        var tree = new DrainTree();
        tree.Add("connected to alpha port <NUM>");
        var pattern = tree.Add("connected to beta port <NUM>");

        Assert.Equal("connected to <*> port <NUM>", pattern);
        Assert.Equal(1, tree.ClusterCount);
    }

    [Fact]
    public void Add_DifferentLengthsNeverMerge()
    {
        var tree = new DrainTree();
        tree.Add("job started");
        tree.Add("job started again");
        Assert.Equal(2, tree.ClusterCount);
    }

    [Fact]
    public void Add_BelowThresholdCreatesNewCluster()
    {
        var tree = new DrainTree(new DrainOptions { SimilarityThreshold = 0.9 });
        tree.Add("disk full on node a");
        tree.Add("disk empty on node b");
        Assert.Equal(2, tree.ClusterCount);
    }

    [Fact]
    public void Add_LeadingTokenRoutesToDifferentLeaves()
    {
        var tree = new DrainTree(new DrainOptions { SimilarityThreshold = 0.1 });
        tree.Add("GET /a 200");
        tree.Add("PUT /a 200");
        Assert.Equal(2, tree.ClusterCount);
    }

    [Fact]
    public void Add_MaxChildrenOverflowGoesToWildcardBranch()
    {
        var tree = new DrainTree(new DrainOptions { MaxChildren = 2, SimilarityThreshold = 0.5 });
        foreach (var verb in new[] { "alpha", "beta", "gamma", "delta", "epsilon" })
        {
            tree.Add($"{verb} service ready now");
        }

        Assert.True(tree.ClusterCount <= 2, $"expected at most 2 clusters, got {tree.ClusterCount}");
    }

    [Fact]
    public void GetTemplates_CountsSamplesAndOrders()
    {
        var tree = new DrainTree(new DrainOptions { MaxSamples = 2 });
        for (var i = 0; i < 5; i++)
        {
            tree.Add("heartbeat ok", $"raw {i}");
        }

        tree.Add("shutdown requested by operator");
        var templates = tree.GetTemplates();

        Assert.Equal(2, templates.Count);
        Assert.Equal("heartbeat ok", templates[0].Pattern);
        Assert.Equal(5, templates[0].Count);
        Assert.Equal(["raw 0", "raw 1"], templates[0].Samples);
        Assert.Equal(6, tree.TotalLines);
    }

    [Fact]
    public void Similarity_IgnoresWildcardsButCountsThemAsParameters()
    {
        var (sim, parameters) = DrainTree.Similarity(["a", "<*>", "c"], ["a", "x", "d"]);
        Assert.Equal(1.0 / 3, sim, 6);
        Assert.Equal(1, parameters);
    }

    [Theory]
    [InlineData(2, 0.4)]
    [InlineData(4, 1.5)]
    [InlineData(4, -0.1)]
    public void Constructor_RejectsInvalidOptions(int depth, double sim)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DrainTree(new DrainOptions { Depth = depth, SimilarityThreshold = sim }));
    }

    [Fact]
    public void Add_TreatsNbspAndCrAsSeparators()
    {
        var tree = new DrainTree();
        var pattern = tree.Add("a b\rc\vd\fe f");

        Assert.Equal("a b c d e f", pattern);
    }

    [Fact]
    public void Add_ExtraDelimitersSplitKeyValues()
    {
        var tree = new DrainTree(new DrainOptions { Depth = 3, SimilarityThreshold = 0.4, ExtraDelimiters = "=" });
        tree.Add("user=alice login");
        tree.Add("user=bob login");
        var pattern = tree.Add("user=carol login");

        Assert.Equal("user <*> login", pattern);
        Assert.Equal(1, tree.ClusterCount);
    }

    [Fact]
    public void Add_DefaultDelimitersKeepEqualsInToken()
    {
        var tree = new DrainTree();
        tree.Add("user=alice login");
        var pattern = tree.Add("user=bob login");

        Assert.Equal("user=alice login", tree.GetTemplates()[0].Pattern);
        Assert.Equal("user=bob login", pattern);
        Assert.Equal(2, tree.ClusterCount);
    }

    [Fact]
    public void Constructor_RejectsNullExtraDelimiters()
    {
        Assert.Throws<ArgumentNullException>(() => new DrainTree(new DrainOptions { ExtraDelimiters = null! }));
    }

    [Fact]
    public void Template_IdIsStableAndPatternSpecific()
    {
        Assert.Equal(Template.IdFor("a <*> b"), Template.IdFor("a <*> b"));
        Assert.NotEqual(Template.IdFor("a <*> b"), Template.IdFor("a <*> c"));
        Assert.Equal(12, Template.IdFor("x").Length);
    }
}
