// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster.Tests;

public class TemplateMinerMultilineTests
{
    [Fact]
    public void Add_StackTracesWithDifferentDepthsShareOneTemplate()
    {
        var miner = new TemplateMiner();
        miner.Add("boom failed\n   at A.B()\n   at C.D()");
        miner.Add("boom failed\n   at X.Y()");

        var snapshot = miner.Snapshot("t");

        Assert.Equal(2, snapshot.TotalLines);
        var template = Assert.Single(snapshot.Templates);
        Assert.Equal("boom failed", template.Pattern);
        Assert.Equal(2L, template.Count);
    }

    [Fact]
    public void Add_PatternAndSamplesContainNoLineBreaks()
    {
        var miner = new TemplateMiner();
        miner.Add("boom failed\n   at A.B()\n   at C.D()");
        miner.Add("boom failed\n   at X.Y()");

        foreach (var template in miner.Snapshot("t").Templates)
        {
            Assert.DoesNotContain('\n', template.Pattern);
            Assert.DoesNotContain('\r', template.Pattern);
            foreach (var sample in template.Samples)
            {
                Assert.DoesNotContain('\n', sample);
                Assert.DoesNotContain('\r', sample);
            }
        }
    }

    [Fact]
    public void Add_LeadingBlankLinesAreSkipped()
    {
        var miner = new TemplateMiner();
        miner.Add("\n\r\n  \nreal line 5\nrest");

        var template = Assert.Single(miner.Snapshot("t").Templates);
        Assert.Equal("real line <NUM>", template.Pattern);
        Assert.Equal("real line 5", Assert.Single(template.Samples));
    }

    [Fact]
    public void Add_CrLfIsHandled()
    {
        var miner = new TemplateMiner();
        miner.Add("first part\r\nsecond");

        var template = Assert.Single(miner.Snapshot("t").Templates);
        Assert.Equal("first part", template.Pattern);
    }

    [Fact]
    public void Add_SingleLineMessageIsUnchanged()
    {
        var miner = new TemplateMiner();
        miner.Add("port 8080 opened");

        var template = Assert.Single(miner.Snapshot("t").Templates);
        Assert.Equal("port 8080 opened", Assert.Single(template.Samples));
    }

    [Fact]
    public void Add_OnlyLineBreaksIsIgnored()
    {
        var miner = new TemplateMiner();
        miner.Add("\n\n");

        Assert.Equal(0, miner.TotalLines);
    }
}
