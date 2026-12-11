// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster.Tests;

public sealed class CliArgumentsParseTests
{
    [Fact]
    public void Parse_DuplicateOptionThrowsUsage()
    {
        var ex = Assert.Throws<UsageException>(() => CliArguments.Parse(["top", "a.log", "-n", "5", "--top", "6"]));

        Assert.Contains("--top", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_DuplicateViaEqualsSyntaxThrows()
    {
        Assert.Throws<UsageException>(() => CliArguments.Parse(["diff", "a", "b", "--min-ratio=2", "--min-ratio", "3"]));
    }

    [Fact]
    public void Parse_RepeatedHelpIsAllowed()
    {
        var cli = CliArguments.Parse(["mine", "-h", "--help"]);

        Assert.True(cli.WantsHelp);
    }

    [Fact]
    public void Parse_DoubleDashEndsOptions()
    {
        var cli = CliArguments.Parse(["top", "--", "-weird.log"]);

        Assert.Equal(["-weird.log"], cli.Positionals);
    }

    [Fact]
    public void Parse_DoubleDashKeepsLaterOptionsAsPositionals()
    {
        var cli = CliArguments.Parse(["mine", "a", "--", "-o", "x", "-h"]);

        Assert.Equal(["a", "-o", "x", "-h"], cli.Positionals);
        Assert.Null(cli.GetString("--output"));
        Assert.False(cli.WantsHelp);
    }
}
