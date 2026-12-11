// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Text;

namespace LogPatternCluster.Tests;

public class LogReaderTests
{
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
    public async Task Plain_SplitsLinesHandlesCrLfAndMissingTrailingNewline()
    {
        var lines = await ReadAll(new LogReader(), Utf8("one\r\ntwo\n\nthree"));
        Assert.Equal(["one", "two", "three"], lines);
    }

    [Fact]
    public async Task Plain_StreamsLargeInputAcrossBufferBoundaries()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 50_000; i++)
        {
            sb.Append("line number ").Append(i).Append(" with ünïcödé\n");
        }

        var lines = await ReadAll(new LogReader(), Utf8(sb.ToString()));
        Assert.Equal(50_000, lines.Count);
        Assert.Equal("line number 49999 with ünïcödé", lines[^1]);
    }

    [Fact]
    public async Task Plain_TruncatesOverlongLines()
    {
        var longLine = new string('x', 200_000);
        var lines = await ReadAll(new LogReader(maxLineBytes: 1024), Utf8(longLine + "\nshort\n"));
        Assert.Equal(2, lines.Count);
        Assert.Equal(1024, lines[0].Length);
        Assert.Equal("short", lines[1]);
    }

    [Fact]
    public async Task Plain_TruncatedAsciiLengthUnchanged()
    {
        var line = new string('x', 100) + "\n";
        var lines = await ReadAll(new LogReader(maxLineBytes: 16), Utf8(line));
        Assert.Equal(16, Assert.Single(lines).Length);

        var streamed = await ReadAllInChunks(new LogReader(maxLineBytes: 16), Utf8(line), chunk: 5);
        Assert.Equal(16, Assert.Single(streamed).Length);
    }

    public static TheoryData<int, string> MultiByteTruncationCases()
    {
        var data = new TheoryData<int, string>();
        foreach (var max in Enumerable.Range(16, 9))
        {
            data.Add(max, "é");
            data.Add(max, "\U0001F600");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(MultiByteTruncationCases))]
    public async Task Plain_TruncationNeverSplitsMultiByteCharacters(int maxLineBytes, string unit)
    {
        var original = string.Concat(Enumerable.Repeat(unit, 20));
        var bytes = Utf8(original + "\n");

        var lines = await ReadAll(new LogReader(maxLineBytes: maxLineBytes), bytes);
        AssertCleanPrefix(Assert.Single(lines), original, maxLineBytes);

        var streamed = await ReadAllInChunks(new LogReader(maxLineBytes: maxLineBytes), bytes, chunk: 5);
        AssertCleanPrefix(Assert.Single(streamed), original, maxLineBytes);
    }

    private static void AssertCleanPrefix(string message, string original, int maxLineBytes)
    {
        Assert.DoesNotContain("�", message);
        Assert.StartsWith(message, original, StringComparison.Ordinal);
        Assert.True(Utf8(message).Length <= maxLineBytes);
    }

    private static async Task<List<string>> ReadAllInChunks(LogReader reader, byte[] data, int chunk)
    {
        using var stream = new ChunkedStream(data, maxChunk: chunk);
        var result = new List<string>();
        await foreach (var message in reader.ReadAsync(stream))
        {
            result.Add(message);
        }

        return result;
    }

    [Fact]
    public async Task Json_ExtractsConfiguredAndNestedFields()
    {
        var data = Utf8("{\"msg\":\"hello\",\"level\":\"info\"}\n{\"log\":{\"text\":\"nested\"}}\n");
        Assert.Equal(["hello"], (await ReadAll(new LogReader(LogFormat.JsonLines, "msg"), data)).Take(1));
        Assert.Equal("nested", (await ReadAll(new LogReader(LogFormat.JsonLines, "log.text"), data))[1]);
    }

    [Fact]
    public async Task Json_FallsBackToRawLineAndCountsMalformed()
    {
        var reader = new LogReader(LogFormat.JsonLines);
        var lines = await ReadAll(reader, Utf8("not json\n{\"other\":1}\n{\"message\":\"ok\"}\n"));
        Assert.Equal(["not json", "{\"other\":1}", "ok"], lines);
        Assert.Equal(2, reader.MalformedRecords);
    }

    [Fact]
    public async Task Journal_ReadsTextAndBinaryMessageFields()
    {
        using var ms = new MemoryStream();
        ms.Write(Utf8("__CURSOR=s=1\nPRIORITY=6\nMESSAGE=service started\n\n"));
        ms.Write(Utf8("__CURSOR=s=2\nMESSAGE\n"));
        var payload = Utf8("line one\nline two");
        ms.Write(BitConverter.GetBytes((long)payload.Length));
        ms.Write(payload);
        ms.Write(Utf8("\n_PID=12\n\n"));
        ms.Write(Utf8("__CURSOR=s=3\nMESSAGE=last without separator\n"));

        var lines = await ReadAll(new LogReader(LogFormat.Journal), ms.ToArray());
        Assert.Equal(["service started", "line one\nline two", "last without separator"], lines);
    }

    [Fact]
    public async Task Journal_SkipsEntriesWithoutMessage()
    {
        var lines = await ReadAll(new LogReader(LogFormat.Journal), Utf8("__CURSOR=a\n_PID=1\n\nMESSAGE=x\n\n"));
        Assert.Equal(["x"], lines);
    }

    [Fact]
    public async Task Journal_HugeNonMessageBinaryFieldIsSkippedAcrossBuffers()
    {
        // Newlines and '=' inside the body must not be parsed as journal fields.
        var pattern = Utf8("line=\n");
        var body = new byte[3 * 1024 * 1024];
        for (var i = 0; i < body.Length; i++)
        {
            body[i] = pattern[i % pattern.Length];
        }

        using var ms = new MemoryStream();
        ms.Write(Utf8("MESSAGE=a\n\n__CURSOR=s=2\nCOREDUMP\n"));
        ms.Write(BitConverter.GetBytes((long)body.Length));
        ms.Write(body);
        ms.Write(Utf8("\nMESSAGE=b\n\n"));

        using var stream = new ChunkedStream(ms.ToArray(), maxChunk: 1000);
        var lines = new List<string>();
        await foreach (var message in new LogReader(LogFormat.Journal).ReadAsync(stream))
        {
            lines.Add(message);
        }

        Assert.Equal(["a", "b"], lines);
    }

    [Fact]
    public async Task Journal_OversizedMessageBinaryFieldIsDroppedNotBuffered()
    {
        using var ms = new MemoryStream();
        ms.Write(Utf8("__CURSOR=s=1\nMESSAGE\n"));
        ms.Write(BitConverter.GetBytes(100L * 1024 * 1024));
        ms.Write(new byte[2 * 1024 * 1024]);

        var lines = await ReadAll(new LogReader(LogFormat.Journal), ms.ToArray());
        Assert.Empty(lines);
    }

    /// <summary>Returns at most <c>maxChunk</c> bytes per read, so buffer boundaries fall at arbitrary offsets.</summary>
    private sealed class ChunkedStream(byte[] data, int maxChunk) : Stream
    {
        private readonly MemoryStream _inner = new(data, writable: false);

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

        public override int Read(byte[] buffer, int offset, int count) =>
            _inner.Read(buffer, offset, Math.Min(count, maxChunk));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer[..Math.Min(buffer.Length, maxChunk)], cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    [Theory]
    [InlineData("plain", LogFormat.Plain)]
    [InlineData("JSONL", LogFormat.JsonLines)]
    [InlineData("journal", LogFormat.Journal)]
    public void FormatParser_AcceptsAliases(string name, LogFormat expected)
    {
        Assert.Equal(expected, LogFormatParser.Parse(name));
    }

    [Fact]
    public void FormatParser_RejectsUnknown()
    {
        Assert.Throws<ArgumentException>(() => LogFormatParser.Parse("xml"));
    }
}
