// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Text.Json;

namespace LogPatternCluster.Tests;

public sealed class SnapshotReadValidationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("snapshot-read-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string WriteFile(string name, string contents)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, contents);
        return path;
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"templates\":null}")]
    [InlineData("{\"templates\":[null]}")]
    [InlineData("{\"totalLines\":5,\"templates\":[{\"id\":\"x\",\"count\":1}]}")]
    [InlineData("{\"totalLines\":-1,\"templates\":[]}")]
    [InlineData("{\"totalLines\":1,\"templates\":[{\"pattern\":\"a\",\"count\":-3}]}")]
    public void Read_RejectsWrongShape(string json)
    {
        var path = WriteFile("wrong.json", json);

        var ex = Assert.Throws<InvalidDataException>(() => SnapshotFile.Read(path));

        Assert.Contains(path, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_RepairsMissingOptionalMembers()
    {
        var path = WriteFile("old.json", "{\"totalLines\":2,\"templates\":[{\"pattern\":\"a <*>\",\"count\":2}]}");

        var snapshot = SnapshotFile.Read(path);

        Assert.Equal(path, snapshot.Source);
        var template = Assert.Single(snapshot.Templates);
        Assert.Empty(template.Samples);
        Assert.Equal(Template.IdFor("a <*>"), template.Id);
    }

    [Fact]
    public void Read_TruncatedSnapshotNeverThrowsUnexpectedTypes()
    {
        var full = Path.Combine(_dir, "full.json");
        var template = new Template(Template.IdFor("a <*>"), "a <*>", 7, ["a 1", "a 2"]);
        SnapshotFile.Write(full, new TemplateSnapshot("app.log", new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero), 7, [template]), "run");
        var bytes = File.ReadAllBytes(full);
        var prefix = Path.Combine(_dir, "prefix.json");

        for (var length = 0; length <= bytes.Length; length += 7)
        {
            File.WriteAllBytes(prefix, bytes[..length]);

            var ex = Record.Exception(() => SnapshotFile.Read(prefix));

            Assert.True(ex is null or JsonException or InvalidDataException, $"length {length}: {ex}");
        }
    }

    [Fact]
    public async Task Diff_WrongShapeSnapshotExitsWith1()
    {
        var emptyObj = WriteFile("package.json", "{}");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var code = await new Commands(stdout, stderr).RunAsync(["diff", emptyObj, emptyObj]);

        Assert.Equal(1, code);
        Assert.StartsWith("error:", stderr.ToString(), StringComparison.Ordinal);
    }
}
