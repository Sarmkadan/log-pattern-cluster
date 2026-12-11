// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster.Tests;

public sealed class CliArgumentsArityTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("logclust-arity-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task<(int Code, string Out, string Err)> Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await new Commands(stdout, stderr).RunAsync(args);
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void Ensure_ThrowsForSurplusPositional()
    {
        var cli = CliArguments.Parse(["diff", "a", "b", "c"]);
        cli.Require(0, "x");
        cli.Require(1, "y");

        var ex = Assert.Throws<UsageException>(() => cli.EnsureNoUnknownOptions());
        Assert.Equal("Unexpected argument 'c' for 'diff'.", ex.Message);
    }

    [Fact]
    public void Ensure_PassesWhenAllPositionalsWereRequired()
    {
        var cli = CliArguments.Parse(["diff", "a", "b"]);
        cli.Require(0, "x");
        cli.Require(1, "y");

        cli.EnsureNoUnknownOptions();
    }

    [Fact]
    public void Ensure_UnknownOptionWinsOverSurplusPositional()
    {
        var cli = CliArguments.Parse(["top", "a", "b", "--bogus", "1"]);
        cli.Require(0, "x");

        var ex = Assert.Throws<UsageException>(() => cli.EnsureNoUnknownOptions());
        Assert.Contains("--bogus", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mine_RejectsSecondInputAndWritesNoSnapshot()
    {
        var log1 = Path.Combine(_dir, "app.log");
        var log2 = Path.Combine(_dir, "app.log.1");
        File.WriteAllLines(log1, ["user 1 logged in"]);
        File.WriteAllLines(log2, ["user 2 logged in"]);
        var output = Path.Combine(_dir, "out.json");

        var (code, _, err) = await Run("mine", log1, log2, "-o", output);

        Assert.Equal(2, code);
        Assert.Contains("Unexpected argument", err, StringComparison.Ordinal);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task Diff_RejectsThirdSnapshot()
    {
        var (code, _, err) = await Run("diff", Path.Combine(_dir, "a.json"), Path.Combine(_dir, "b.json"), Path.Combine(_dir, "c.json"));

        Assert.Equal(2, code);
        Assert.Contains("Unexpected argument", err, StringComparison.Ordinal);
    }
}
