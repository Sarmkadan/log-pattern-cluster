// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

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
    [InlineData("addr 0xDEADbeef ok", "addr <HEX> ok")]
    [InlineData("commit 9fceb02d0ae598e95dc970b74767f19372d61af8", "commit <HEX>")]
    [InlineData("took 12.5 s and -3 retries", "took <NUM> s and <NUM> retries")]
    public void Mask_ReplacesKnownVariables(string input, string expected)
    {
        Assert.Equal(expected, _masker.Mask(input));
    }

    [Theory]
    [InlineData("user42 logged in")]
    [InlineData("deadbeef is a word")]
    [InlineData("version v1.2.3")]
    public void Mask_LeavesIdentifiersAndWordsAlone(string input)
    {
        Assert.Equal(input, _masker.Mask(input));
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
}
