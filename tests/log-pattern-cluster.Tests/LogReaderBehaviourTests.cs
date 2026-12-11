// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Text;

namespace LogPatternCluster.Tests;

public sealed class LogReaderBehaviourTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "log-reader-behaviour-" + Guid.NewGuid().ToString("N"));

    public LogReaderBehaviourTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static async Task<List<string>> ReadAll(LogReader reader, byte[] data)
    {
        using var stream = new MemoryStream(data);
        var result = new List<string>();
        await foreach (var message in reader.ReadAsync(stream))
        {
            result.Add(message);
        }

        return result;
    }

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public async Task ReadAsync_PreCancelledTokenThrowsOperationCanceled()
    {
        using var stream = new MemoryStream(Utf8("one\ntwo\n"));
        var reader = new LogReader();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var message in reader.ReadAsync(stream, new CancellationToken(true)))
            {
            }
        });
    }

    [Fact]
    public async Task ReadAsync_CancelMidStreamStopsEnumeration()
    {
        using var cts = new CancellationTokenSource();
        var reader = new LogReader();
        var seen = new List<string>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var message in reader.ReadAsync(new SlowStream(), cts.Token))
            {
                seen.Add(message);
                if (seen.Count == 3)
                {
                    await cts.CancelAsync();
                }
            }
        });

        Assert.InRange(seen.Count, 3, 5);
    }

    [Fact]
    public async Task ReadAsync_LeavesStreamOpen()
    {
        using var stream = new MemoryStream(Utf8("one\ntwo\n"));
        var lines = new List<string>();
        await foreach (var message in new LogReader().ReadAsync(stream))
        {
            lines.Add(message);
        }

        Assert.Equal(["one", "two"], lines);
        Assert.True(stream.CanRead);
    }

    [Fact]
    public async Task ReadAsync_LeavesStreamOpenWhenConsumerBreaksEarly()
    {
        using var stream = new MemoryStream(Utf8("one\ntwo\n"));
        string? first = null;
        await foreach (var message in new LogReader().ReadAsync(stream))
        {
            first = message;
            break;
        }

        Assert.Equal("one", first);
        Assert.True(stream.CanRead);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n\r\n\n")]
    public async Task ReadAsync_EmptyAndNewlineOnlyStreamsYieldNothing(string input)
    {
        var lines = await ReadAll(new LogReader(), Utf8(input));
        Assert.Empty(lines);
    }

    [Fact]
    public async Task Plain_InvalidUtf8BecomesReplacementCharacter()
    {
        var data = new byte[] { (byte)'o', (byte)'k', (byte)' ', 0xC3, 0x28 }
            .Concat(Utf8(" end\n"))
            .ToArray();

        var lines = await ReadAll(new LogReader(), data);

        var message = Assert.Single(lines);
        Assert.StartsWith("ok ", message, StringComparison.Ordinal);
        Assert.Contains('�', message);
    }

    [Fact]
    public async Task Plain_LineOfExactlyMaxBytesIsNotTruncated()
    {
        var line = await ReadAll(new LogReader(maxLineBytes: 32), Utf8(new string('x', 32) + "\n"));
        Assert.Equal(32, Assert.Single(line).Length);
    }

    [Fact]
    public async Task Plain_LineOneByteOverMaxBytesIsTruncatedToMax()
    {
        var line = await ReadAll(new LogReader(maxLineBytes: 32), Utf8(new string('x', 33) + "\n"));
        Assert.Equal(32, Assert.Single(line).Length);
    }

    [Fact]
    public async Task Json_NonStringValuesUseRawJsonText()
    {
        var reader = new LogReader(LogFormat.JsonLines, "v");
        var lines = await ReadAll(reader, Utf8(
            "{\"v\":42}\n" +
            "{\"v\":true}\n" +
            "{\"v\":null}\n" +
            "{\"v\":{\"a\":1}}\n" +
            "{\"v\":[1,2]}\n"));

        Assert.Equal(["42", "true", "null", "{\"a\":1}", "[1,2]"], lines);
        Assert.Equal(0, reader.MalformedRecords);
    }

    [Fact]
    public async Task Json_NonObjectRootIsMalformed()
    {
        var reader = new LogReader(LogFormat.JsonLines);
        var lines = await ReadAll(reader, Utf8("[1,2]\n\"text\"\n7\n"));

        Assert.Equal(["[1,2]", "\"text\"", "7"], lines);
        Assert.Equal(3, reader.MalformedRecords);
    }

    [Fact]
    public async Task Json_EmptyStringMessageIsYielded()
    {
        var lines = await ReadAll(new LogReader(LogFormat.JsonLines), Utf8("{\"message\":\"\"}\n"));
        Assert.Equal([""], lines);
    }

    [Fact]
    public async Task Journal_PendingMessageIsFlushedAtEndOfStream()
    {
        var lines = await ReadAll(new LogReader(LogFormat.Journal), Utf8("MESSAGE=first\n\nMESSAGE=last\n_PID=1\n"));
        Assert.Equal(["first", "last"], lines);
    }

    [Fact]
    public async Task Journal_LastMessageFieldInEntryWins()
    {
        var lines = await ReadAll(new LogReader(LogFormat.Journal), Utf8("MESSAGE=a\nMESSAGE=b\n\n"));
        Assert.Equal(["b"], lines);
    }

    [Fact]
    public async Task Journal_ConsecutiveBlankLinesDoNotEmitEmptyEntries()
    {
        var lines = await ReadAll(new LogReader(LogFormat.Journal), Utf8("MESSAGE=a\n\n\n\nMESSAGE=b\n\n"));
        Assert.Equal(["a", "b"], lines);
    }

    [Fact]
    public async Task ReadFileAsync_MissingFileThrowsFileNotFound()
    {
        var path = Path.Combine(_dir, "does-not-exist.log");
        var reader = new LogReader();

        await Assert.ThrowsAsync<FileNotFoundException>(async () =>
        {
            await foreach (var message in reader.ReadFileAsync(path))
            {
            }
        });
    }

    [Fact]
    public async Task ReadFileAsync_ReadsFileWhileAnotherHandleHasItOpenForWriting()
    {
        var path = Path.Combine(_dir, "live.log");
        using var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        var payload = Utf8("first line\nsecond line\n");
        await writer.WriteAsync(payload);
        await writer.FlushAsync();

        var lines = new List<string>();
        await foreach (var message in new LogReader().ReadFileAsync(path))
        {
            lines.Add(message);
        }

        Assert.Equal(["first line", "second line"], lines);
    }

    /// <summary>Returns one 10-byte line per read and never reaches end of stream; honours cancellation like a real stream.</summary>
    private sealed class SlowStream : Stream
    {
        private static readonly byte[] Line = Encoding.ASCII.GetBytes("line-0001\n");

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Line.CopyTo(buffer.AsSpan(offset, count));
            return Line.Length;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            Line.CopyTo(buffer);
            return Line.Length;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
