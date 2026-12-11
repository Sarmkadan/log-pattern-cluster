// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Collections;

namespace LogPatternCluster.Tests;

public sealed class SnapshotAtomicWriteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "snapshot-atomic-" + Guid.NewGuid().ToString("N"));

    public SnapshotAtomicWriteTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static TemplateSnapshot Sample(long total) => new(
        "app.log",
        new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero),
        total,
        [new Template(Template.IdFor("a <*>"), "a <*>", 7, ["a 1"])]);

    private static TemplateSnapshot Failing() => new(
        "app.log",
        new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero),
        99,
        new ThrowingList());

    [Fact]
    public void Write_FailureKeepsPreviousSnapshotIntact()
    {
        var snap = Path.Combine(_dir, "snap.json");
        SnapshotFile.Write(snap, Sample(10), "run");
        var before = File.ReadAllText(snap);

        var ex = Assert.Throws<InvalidOperationException>(() => SnapshotFile.Write(snap, Failing(), "run"));

        Assert.Equal("boom", ex.Message);
        Assert.Equal(before, File.ReadAllText(snap));
        Assert.Equal(10, SnapshotFile.Read(snap).TotalLines);
    }

    [Fact]
    public void Write_FailureLeavesNoTempFiles()
    {
        var snap = Path.Combine(_dir, "snap.json");
        SnapshotFile.Write(snap, Sample(10), "run");

        Assert.Throws<InvalidOperationException>(() => SnapshotFile.Write(snap, Failing(), "run"));

        Assert.Equal([snap], Directory.GetFiles(_dir));
    }

    [Fact]
    public void Write_FailureOnNewPathCreatesNothing()
    {
        var snap = Path.Combine(_dir, "new.json");

        Assert.Throws<InvalidOperationException>(() => SnapshotFile.Write(snap, Failing(), "run"));

        Assert.Empty(Directory.GetFiles(_dir));
        Assert.Empty(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void Write_OverwritesExistingSnapshot()
    {
        var snap = Path.Combine(_dir, "snap.json");

        SnapshotFile.Write(snap, Sample(10), "run");
        SnapshotFile.Write(snap, Sample(20), "run");

        Assert.Equal(20, SnapshotFile.Read(snap).TotalLines);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        Assert.Equal([snap], Directory.GetFiles(_dir));
    }

    [Fact]
    public void Write_RelativePathWorks()
    {
        var sub = Path.Combine(_dir, "sub");
        Directory.CreateDirectory(sub);
        var location = Path.Combine(sub, "..", "snap2.json");

        SnapshotFile.Write(location, Sample(30), "run");

        Assert.Equal(30, SnapshotFile.Read(Path.Combine(_dir, "snap2.json")).TotalLines);
        Assert.Equal([Path.Combine(_dir, "snap2.json")], Directory.GetFiles(_dir));
    }

    private sealed class ThrowingList : IReadOnlyList<Template>
    {
        public int Count => 2;

        public Template this[int index] => index == 0 ? new Template(Template.IdFor("a <*>"), "a <*>", 7, ["a 1"]) : throw new InvalidOperationException("boom");

        public IEnumerator<Template> GetEnumerator()
        {
            yield return this[0];
            throw new InvalidOperationException("boom");
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
