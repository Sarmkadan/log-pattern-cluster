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

    [Fact]
    public void Add_LinesShorterThanKeyedDepthAreRoutedByEveryToken()
    {
        // Depth 6 keys four levels, but a two-token line only has two, so both tokens are literal route keys.
        // Lines that differ in either token never share a leaf, even though their similarity (1/2) is above 0.4.
        var tree = new DrainTree(new DrainOptions { Depth = 6 });
        tree.Add("fetch alpha");
        var pattern = tree.Add("fetch beta");

        Assert.Equal("fetch beta", pattern);
        Assert.Equal(2, tree.ClusterCount);

        Assert.Equal("fetch alpha", tree.Add("fetch alpha"));
        Assert.Equal(2, tree.ClusterCount);
    }

    [Fact]
    public void Add_SingleTokenLineClustersOnlyWithIdenticalLines()
    {
        var tree = new DrainTree();
        tree.Add("ready");
        tree.Add("ready");
        tree.Add("down");

        var templates = tree.GetTemplates();
        Assert.Equal(2, templates.Count);
        Assert.Equal("ready", templates[0].Pattern);
        Assert.Equal(2, templates[0].Count);
        Assert.Equal("down", templates[1].Pattern);
    }

    [Fact]
    public void Add_TabSeparatedTokensMatchSpaceSeparatedLines()
    {
        var tree = new DrainTree();
        var pattern = tree.Add("GET\t/a\t200");
        var spaced = tree.Add("GET /a 200");
        var collapsed = tree.Add("GET\t\t/a  200");

        Assert.Equal("GET /a 200", pattern);
        Assert.Equal("GET /a 200", spaced);
        Assert.Equal("GET /a 200", collapsed);
        Assert.Equal(1, tree.ClusterCount);
        Assert.Equal(3, tree.GetTemplates()[0].Count);
    }

    [Fact]
    public void Add_MaxChildrenOfOneSendsEveryLineToWildcardBranch()
    {
        var tree = new DrainTree(new DrainOptions { MaxChildren = 1, SimilarityThreshold = 0.5 });
        tree.Add("GET /a ok");
        var pattern = tree.Add("PUT /a ok");

        Assert.Equal("<*> /a ok", pattern);
        Assert.Equal(1, tree.ClusterCount);

        var control = new DrainTree(new DrainOptions { SimilarityThreshold = 0.5 });
        control.Add("GET /a ok");
        control.Add("PUT /a ok");
        Assert.Equal(2, control.ClusterCount);
    }

    [Fact]
    public void Add_LeadingTokenWithDigitsRoutesToWildcardBranch()
    {
        var tree = new DrainTree();
        tree.Add("user42 logged in");
        var pattern = tree.Add("admin9 logged in");

        Assert.Equal("<*> logged in", pattern);
        Assert.Equal(1, tree.ClusterCount);

        var control = new DrainTree();
        control.Add("user logged in");
        control.Add("admin logged in");
        Assert.Equal(2, control.ClusterCount);
    }

    [Fact]
    public void GetTemplates_MergesClustersThatShareAPatternWithSummedCountAndCappedSamples()
    {
        // A literal "<*>" in the input is never a matching token in Similarity, so with a threshold of 0.75
        // each identical "<*> a" line becomes its own cluster, and all three share one pattern.
        var tree = new DrainTree(new DrainOptions { SimilarityThreshold = 0.75, MaxSamples = 2 });
        tree.Add("<*> a", "raw 1");
        tree.Add("<*> a", "raw 2");
        tree.Add("<*> a", "raw 3");

        Assert.Equal(3, tree.ClusterCount);
        var templates = tree.GetTemplates();
        Assert.Single(templates);
        Assert.Equal("<*> a", templates[0].Pattern);
        Assert.Equal(Template.IdFor("<*> a"), templates[0].Id);
        Assert.Equal(3, templates[0].Count);
        Assert.Equal(["raw 1", "raw 2"], templates[0].Samples);
    }

    [Fact]
    public void Add_MaxSamplesZeroCountsLinesWithoutKeepingSamples()
    {
        var tree = new DrainTree(new DrainOptions { MaxSamples = 0 });
        tree.Add("cache miss", "raw 1");
        tree.Add("cache miss", "raw 2");

        var templates = tree.GetTemplates();
        Assert.Single(templates);
        Assert.Equal(2, templates[0].Count);
        Assert.Empty(templates[0].Samples);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void Add_BlankMaskedInputIsClusteredAsZeroTokenPattern(string masked)
    {
        var tree = new DrainTree();
        var pattern = tree.Add(masked);
        tree.Add("\t");

        Assert.Equal(string.Empty, pattern);
        Assert.Equal(1, tree.ClusterCount);
        Assert.Equal(2, tree.TotalLines);
        var templates = tree.GetTemplates();
        Assert.Single(templates);
        Assert.Equal(string.Empty, templates[0].Pattern);
        Assert.Equal(2, templates[0].Count);
    }

    [Fact]
    public void Add_SimilarityThresholdZeroJoinsAnyLineInTheSameLeaf()
    {
        var tree = new DrainTree(new DrainOptions { Depth = 3, SimilarityThreshold = 0 });
        tree.Add("a b c");
        tree.Add("a x z");
        var pattern = tree.Add("a q r");

        Assert.Equal("a <*> <*>", pattern);
        Assert.Equal(1, tree.ClusterCount);

        tree.Add("z b c");
        Assert.Equal(2, tree.ClusterCount);
    }

    [Fact]
    public void Add_SimilarityThresholdOneJoinsOnlyIdenticalLines()
    {
        var tree = new DrainTree(new DrainOptions { SimilarityThreshold = 1 });
        tree.Add("a b c");
        tree.Add("a b c");
        Assert.Equal(1, tree.ClusterCount);

        tree.Add("a b d");
        var templates = tree.GetTemplates();
        Assert.Equal(2, tree.ClusterCount);
        Assert.Equal(["a b c", "a b d"], templates.Select(t => t.Pattern));
        Assert.Equal(2, templates[0].Count);
    }
}
