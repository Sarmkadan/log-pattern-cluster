// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster.Tests;

public class TemplateMinerTests
{
    [Fact]
    public void Mine_RecoversKnownTemplatesFromShuffledCorpus()
    {
        var lines = SyntheticCorpus.Shuffle(
            SyntheticCorpus.Login(500)
                .Concat(SyntheticCorpus.Requests(300))
                .Concat(SyntheticCorpus.CacheMiss(200))
                .Concat(SyntheticCorpus.Errors(50)));

        var snapshot = SyntheticCorpus.Mine(lines);

        Assert.Equal(1050, snapshot.TotalLines);
        Assert.Collection(
            snapshot.Templates,
            t => Assert.Equal(("<TS> INFO user <NUM> logged in from <IP>", 500L), (t.Pattern, t.Count)),
            t => Assert.Equal(("request <GUID> completed in <NUM> ms status <NUM>", 300L), (t.Pattern, t.Count)),
            t => Assert.Equal(("cache miss for key <*> on shard <HEX>", 200L), (t.Pattern, t.Count)),
            t => Assert.Equal(("ERROR payment gateway timeout after <NUM> retries", 50L), (t.Pattern, t.Count)));
    }

    [Fact]
    public void Mine_IsOrderIndependentForMaskedCorpus()
    {
        var corpus = SyntheticCorpus.Login(100).Concat(SyntheticCorpus.CacheMiss(100)).ToList();
        var a = SyntheticCorpus.Mine(corpus).Templates.Select(t => (t.Pattern, t.Count));
        var b = SyntheticCorpus.Mine(SyntheticCorpus.Shuffle(corpus, 99)).Templates.Select(t => (t.Pattern, t.Count));
        Assert.Equal(a.OrderBy(x => x.Pattern), b.OrderBy(x => x.Pattern));
    }

    [Fact]
    public void Add_IgnoresBlankMessages()
    {
        var miner = new TemplateMiner();
        miner.Add("");
        miner.Add("   ");
        miner.Add("real line");
        Assert.Equal(1, miner.TotalLines);
    }

    [Fact]
    public void Snapshot_UsesInjectedClockAndKeepsRawSamples()
    {
        var time = new FixedTime(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var miner = new TemplateMiner(time: time);
        miner.Add("port 8080 opened");
        var snapshot = miner.Snapshot("src");
        Assert.Equal(time.Now, snapshot.CreatedUtc);
        Assert.Equal("port 8080 opened", snapshot.Templates[0].Samples[0]);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
