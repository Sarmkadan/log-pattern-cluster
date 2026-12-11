// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster.Tests;

public sealed class CliMineOutputTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("logclust-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string WriteLog(string name, IEnumerable<string> lines)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllLines(path, lines);
        return path;
    }

    private static async Task<(int Code, string Out, string Err)> Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await new Commands(stdout, stderr).RunAsync(args);
        return (code, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public async Task Mine_OutputEqualToInputIsRejectedAndInputSurvives()
    {
        var log = WriteLog("app.log", SyntheticCorpus.Login(20));
        var before = await File.ReadAllBytesAsync(log);

        var (code, _, err) = await Run("mine", log, "-o", log);

        Assert.Equal(2, code);
        Assert.Contains("must not be the input file", err, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllBytesAsync(log));
    }

    [Fact]
    public async Task Mine_OutputEqualToInputViaDotSegmentIsRejected()
    {
        var log = WriteLog("app.log", SyntheticCorpus.Login(20));
        var dotted = Path.Combine(_dir, ".", "app.log");

        var (code, _, err) = await Run("mine", log, "-o", dotted);

        Assert.Equal(2, code);
        Assert.Contains("must not be the input file", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mine_MissingOutputDirectoryIsUsageError()
    {
        var log = WriteLog("app.log", SyntheticCorpus.Login(20));
        var output = Path.Combine(_dir, "missing", "snap.json");

        var (code, _, err) = await Run("mine", log, "-o", output);

        Assert.Equal(2, code);
        Assert.Contains("does not exist", err, StringComparison.Ordinal);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task Mine_OutputIsDirectoryIsUsageError()
    {
        var log = WriteLog("app.log", SyntheticCorpus.Login(20));

        var (code, _, err) = await Run("mine", log, "-o", _dir);

        Assert.Equal(2, code);
        Assert.Contains("is a directory", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mine_DbOutputWithRunSuffixInMissingDirectoryIsUsageError()
    {
        var log = WriteLog("app.log", SyntheticCorpus.Login(20));
        var output = Path.Combine(_dir, "missing", "runs.db") + "#r1";

        var (code, _, err) = await Run("mine", log, "-o", output);

        Assert.Equal(2, code);
        Assert.Contains("does not exist", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mine_ValidOutputStillWorks()
    {
        var log = WriteLog("app.log", SyntheticCorpus.Login(20));
        var output = Path.Combine(_dir, "snap.json");

        var (code, _, _) = await Run("mine", log, "-o", output);

        Assert.Equal(0, code);
        Assert.True(File.Exists(output));
    }
}
