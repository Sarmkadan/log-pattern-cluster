// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using Microsoft.Data.Sqlite;

namespace LogPatternCluster.Tests;

public sealed class CliErrorMappingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("logclust-errors-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task<(int Code, string Out, string Err)> Run(CancellationToken cancellationToken, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await new Commands(stdout, stderr).RunAsync(args, cancellationToken);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private static Task<(int Code, string Out, string Err)> Run(params string[] args) => Run(CancellationToken.None, args);

    private static void WriteNonDatabase(string path) =>
        File.WriteAllText(path, string.Concat(Enumerable.Repeat("this is not a database", 200)));

    [Fact]
    public async Task Top_CancelledTokenReturns130()
    {
        var log = Path.Combine(_dir, "app.log");
        File.WriteAllLines(log, Enumerable.Range(1, 100).Select(i => $"request {i} finished in {i} ms"));

        var (code, _, err) = await Run(new CancellationToken(canceled: true), "top", log);

        Assert.Equal(130, code);
        Assert.Contains("cancelled", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diff_NonSqliteFileWithDbExtensionReturns1()
    {
        var broken = Path.Combine(_dir, "broken.db");
        WriteNonDatabase(broken);

        var (code, _, err) = await Run("diff", broken, broken);

        Assert.Equal(1, code);
        Assert.StartsWith("error:", err, StringComparison.Ordinal);
        Assert.DoesNotContain("Exception", err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diff_BrokenDbFileIsNotLeftLocked()
    {
        var broken = Path.Combine(_dir, "broken.db");
        WriteNonDatabase(broken);
        await Run("diff", broken, broken);

        File.Delete(broken);

        Assert.False(File.Exists(broken));
    }

    [Fact]
    public async Task Diff_CorruptCreatedUtcReturns1()
    {
        var db = Path.Combine(_dir, "runs.db");
        var snapshot = new TemplateSnapshot(
            "app.log",
            new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero),
            10,
            [new Template(Template.IdFor("a <*>"), "a <*>", 7, ["a 1"])]);
        using (var store = new TemplateStore(db))
        {
            store.Save("v1", snapshot);
        }

        using (var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            raw.Open();
            using var update = raw.CreateCommand();
            update.CommandText = "UPDATE runs SET created_utc = 'garbage'";
            update.ExecuteNonQuery();
        }

        var (code, _, err) = await Run("diff", db, db);

        Assert.Equal(1, code);
        Assert.StartsWith("error:", err, StringComparison.Ordinal);
    }
}
