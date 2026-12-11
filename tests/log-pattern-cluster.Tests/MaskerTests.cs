// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Diagnostics;

namespace LogPatternCluster.Tests;

public class MaskerTests
{
    private readonly Masker _masker = new();

    [Theory]
    [InlineData("at 2026-12-01T10:00:00.123Z done", "at <TS> done")]
    [InlineData("at 2026-12-01 10:00:00,5+02:00 done", "at <TS> done")]
    [InlineData("Dec  1 10:00:00 host sshd", "<TS> host sshd")]
    [InlineData("id 3f2504e0-4f89-11d3-9a0c-0305e82c3301 ok", "id <GUID> ok")]
    [InlineData("from 192.168.1.20:8080 ok", "from <IP> ok")]
    [InlineData("from fe80::1ff:fe23:4567:890a ok", "from <IP> ok")]
    [InlineData("from 2001:db8::1 ok", "from <IP> ok")]
    [InlineData("from ::1 ok", "from <IP> ok")]
    [InlineData("from 1.2.3.4 ok", "from <IP> ok")]
    [InlineData("addr 0xDEADbeef ok", "addr <HEX> ok")]
    [InlineData("commit 9fceb02d0ae598e95dc970b74767f19372d61af8", "commit <HEX>")]
    [InlineData("took 12.5 s and -3 retries", "took <NUM> s and <NUM> retries")]
    [InlineData("waited 200ms and 5s", "waited <NUM>ms and <NUM>s")]
    [InlineData("sent 1.5MB.", "sent <NUM>MB.")]
    public void Mask_ReplacesKnownVariables(string input, string expected)
    {
        Assert.Equal(expected, _masker.Mask(input));
    }

    [Theory]
    [InlineData("user42 logged in")]
    [InlineData("deadbeef is a word")]
    [InlineData("version v1.2.3")]
    [InlineData("version 1.2.3.4 installed")]
    [InlineData("Version=1.2.3.4 installed")]
    [InlineData("rev 10.0.0.1.5 built")]
    [InlineData("a:b:: ok")]
    [InlineData("dead::beef ok")]
    [InlineData("std::vector<int> items")]
    [InlineData("Foo::Bar() called")]
    [InlineData("item5ms and xs2")]
    public void Mask_LeavesIdentifiersAndWordsAlone(string input)
    {
        Assert.Equal(input, _masker.Mask(input));
    }

    [Fact]
    public void Mask_BareClockTimeIsNotATimestamp()
    {
        Assert.Equal("elapsed <NUM>:<NUM>:<NUM> done", _masker.Mask("elapsed 00:00:05 done"));
    }

    [Fact]
    public void Mask_100kSyntheticLines_CompletesWithinBound()
    {
        var lines = SyntheticCorpus.Login(25_000)
            .Concat(SyntheticCorpus.Requests(25_000))
            .Concat(SyntheticCorpus.CacheMiss(25_000))
            .Concat(SyntheticCorpus.Errors(25_000))
            .ToList();

        var stopwatch = Stopwatch.StartNew();
        foreach (var line in lines)
        {
            _masker.Mask(line);
        }

        stopwatch.Stop();
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10),
            $"Masking {lines.Count} lines took {stopwatch.Elapsed}, expected under 10 s.");
    }

    [Fact]
    public void Mask_InvalidIpOctetIsNotAnIp()
    {
        Assert.DoesNotContain("<IP>", _masker.Mask("value 999.1.1.1 seen"), StringComparison.Ordinal);
    }

    [Fact]
    public void Mask_AppliesExtraRulesAfterBuiltIns()
    {
        var masker = new Masker([(@"user=\w+", "user=<USER>")]);
        Assert.Equal("user=<USER> took <NUM> ms", masker.Mask("user=alice took 12 ms"));
    }

    [Fact]
    public void Mask_CatastrophicExtraRuleThrowsInvalidData()
    {
        var masker = new Masker([(@"(a+)+$", "X")]);
        var input = new string('a', 40) + "!";

        var stopwatch = Stopwatch.StartNew();
        var ex = Assert.Throws<InvalidDataException>(() => masker.Mask(input));
        stopwatch.Stop();

        Assert.Contains("#1", ex.Message, StringComparison.Ordinal);
        Assert.Contains("(a+)+$", ex.Message, StringComparison.Ordinal);
        Assert.IsType<System.Text.RegularExpressions.RegexMatchTimeoutException>(ex.InnerException);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            $"Timed-out rule took {stopwatch.Elapsed} to fail, expected under 5 s.");
    }

    [Fact]
    public void Ctor_RejectsReplacementWithUnknownGroup()
    {
        var ex = Assert.Throws<ArgumentException>(() => new Masker([(@"(\d+)", "$2")]));
        Assert.Contains("#1", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Mask_ValidGroupReferencesStillWork()
    {
        var masker = new Masker([(@"user=(\w+)", "user=<U:$1>")]);
        Assert.Equal("user=<U:alice> ok", masker.Mask("user=alice ok"));
    }
}
