// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Buffers.Binary;
using System.Text;

namespace LogPatternCluster.Tests;

public class LogReaderSplitReadTests
{
    public static TheoryData<int> Seeds()
    {
        var seeds = new TheoryData<int>();
        for (var seed = 1; seed <= 16; seed++)
        {
            seeds.Add(seed);
        }

        return seeds;
    }

    public static TheoryData<long> NegativeLengths()
    {
        var lengths = new TheoryData<long>();
        lengths.Add(-1L);
        lengths.Add(long.MinValue);
        return lengths;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task Plain_RandomReadSizesMatchSingleRead(int seed)
    {
        var data = Utf8("one\r\ntwo\r\n\r\nü€😀 line\n" + new string('x', 40) + "é\nlast");
        var expected = new[] { "one", "two", "ü€😀 line", new string('x', 16), "last" };

        var single = await ReadAll(new LogReader(LogFormat.Plain, maxLineBytes: 16), new MemoryStream(data));
        Assert.Equal(expected, single);

        var split = await ReadAll(new LogReader(LogFormat.Plain, maxLineBytes: 16), new SplitStream(data, RandomSizes(seed)));
        Assert.Equal(single, split);
    }

    [Fact]
    public async Task Plain_OverlongLineWithoutNewlineIsTruncatedAcrossReads()
    {
        // The first read ends after 17 bytes, so the overlong line is cut before the final read arrives.
        var data = Utf8(new string('x', 20));
        var expected = new[] { new string('x', 16) };

        var single = await ReadAll(new LogReader(LogFormat.Plain, maxLineBytes: 16), new MemoryStream(data));
        Assert.Equal(expected, single);

        var split = await ReadAll(new LogReader(LogFormat.Plain, maxLineBytes: 16), new SplitStream(data, SizesForCuts(17)));
        Assert.Equal(expected, split);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task Json_RandomReadSizesMatchSingleRead(int seed)
    {
        var data = Utf8("{\"message\":\"héllo\"}\r\nnot json\r\n{\"message\":\"x\\ud800\"}\n{\"other\":1}\n{\"message\":\"tail\"}");
        var expected = new[] { "héllo", "not json", "{\"message\":\"x\\ud800\"}", "{\"other\":1}", "tail" };

        var single = await ReadAll(new LogReader(LogFormat.JsonLines), new MemoryStream(data));
        Assert.Equal(expected, single);

        var split = await ReadAll(new LogReader(LogFormat.JsonLines), new SplitStream(data, RandomSizes(seed)));
        Assert.Equal(single, split);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task Journal_RandomReadSizesMatchSingleRead(int seed)
    {
        var data = JournalSample();
        var expected = JournalExpected;

        var single = await ReadAll(new LogReader(LogFormat.Journal), new MemoryStream(data));
        Assert.Equal(expected, single);

        var split = await ReadAll(new LogReader(LogFormat.Journal), new SplitStream(data, RandomSizes(seed)));
        Assert.Equal(single, split);
    }

    [Fact]
    public async Task Journal_EverySingleSplitPointMatchesSingleRead()
    {
        var data = JournalSample();

        for (var cut = 1; cut < data.Length; cut++)
        {
            var split = await ReadAll(new LogReader(LogFormat.Journal), new SplitStream(data, SizesForCuts(cut)));
            Assert.Equal(JournalExpected, split);
        }
    }

    [Fact]
    public async Task Journal_OneByteReadsMatchSingleRead()
    {
        var data = JournalSample();
        var split = await ReadAll(new LogReader(LogFormat.Journal), new SplitStream(data, Enumerable.Repeat(1, data.Length)));
        Assert.Equal(JournalExpected, split);
    }

    [Fact]
    public async Task Journal_CrLfSplitBetweenReadsMatchesSingleRead()
    {
        var data = JournalSample();
        var splitPoints = 0;

        for (var i = 0; i + 1 < data.Length; i++)
        {
            if (data[i] != '\r' || data[i + 1] != '\n')
            {
                continue;
            }

            splitPoints++;
            // Cut between '\r' and '\n' so the first read ends with a bare carriage return.
            var split = await ReadAll(new LogReader(LogFormat.Journal), new SplitStream(data, SizesForCuts(i + 1)));
            Assert.Equal(JournalExpected, split);
        }

        Assert.True(splitPoints > 0);
    }

    [Fact]
    public async Task Journal_TruncatedBinaryLengthAtEofIsDropped()
    {
        var prefix = Utf8("MESSAGE=before\n\nMESSAGE\n");
        var tail = new byte[] { 0x0A, 0, 0, 0 };
        await AssertTruncatedTailDropped(Concat(prefix, tail));
    }

    [Fact]
    public async Task Journal_TruncatedBinaryBodyAtEofIsDropped()
    {
        var prefix = Utf8("MESSAGE=before\n\nMESSAGE\n");
        var tail = Concat(Length(10), Utf8("abc"));
        await AssertTruncatedTailDropped(Concat(prefix, tail));
    }

    [Fact]
    public async Task Journal_CompleteBinaryBodyAtEofWithoutNewlineIsKept()
    {
        var data = Concat(Utf8("MESSAGE=before\n\nMESSAGE\n"), Length(5), Utf8("hello"));
        var expected = new[] { "before", "hello" };

        var single = await ReadAll(new LogReader(LogFormat.Journal), new MemoryStream(data));
        Assert.Equal(expected, single);

        var split = await ReadAll(new LogReader(LogFormat.Journal), new SplitStream(data, Enumerable.Repeat(1, data.Length)));
        Assert.Equal(expected, split);
    }

    [Theory]
    [MemberData(nameof(NegativeLengths))]
    public async Task Journal_NegativeBinaryLengthDiscardsRemainder(long length)
    {
        var data = Concat(Utf8("MESSAGE=before\n\nMESSAGE\n"), Length(length), Utf8("MESSAGE=after\n\n"));
        var expected = new[] { "before" };

        var single = await ReadAll(new LogReader(LogFormat.Journal), new MemoryStream(data));
        Assert.Equal(expected, single);

        var split = await ReadAll(new LogReader(LogFormat.Journal), new SplitStream(data, RandomSizes(7)));
        Assert.Equal(expected, split);
    }

    private static async Task AssertTruncatedTailDropped(byte[] data)
    {
        var expected = new[] { "before" };

        var single = await ReadAll(new LogReader(LogFormat.Journal), new MemoryStream(data));
        Assert.Equal(expected, single);

        var split = await ReadAll(new LogReader(LogFormat.Journal), new SplitStream(data, Enumerable.Repeat(1, data.Length)));
        Assert.Equal(expected, split);
    }

    /// <summary>
    /// Journal export with text and binary fields, a binary body containing '\n' and '=', a CRLF binary header,
    /// a non-MESSAGE binary field, and a last record without a trailing separator.
    /// </summary>
    private static byte[] JournalSample()
    {
        using var ms = new MemoryStream();
        ms.Write(Utf8("__CURSOR=s=1\r\nPRIORITY=6\r\nMESSAGE=service started\r\n\r\n"));

        ms.Write(Utf8("__CURSOR=s=2\nMESSAGE\n"));
        ms.Write(Length(Utf8("line one\nline two ü").Length));
        ms.Write(Utf8("line one\nline two ü"));
        ms.Write(Utf8("\n_PID=12\n\n"));

        ms.Write(Utf8("__CURSOR=s=3\r\nMESSAGE\r\n"));
        ms.Write(Length(Utf8("a\nb=c").Length));
        ms.Write(Utf8("a\nb=c"));
        ms.Write(Utf8("\n\n"));

        ms.Write(Utf8("_BLOB\n"));
        ms.Write(Length(3));
        ms.Write(Utf8("=\n\n"));
        ms.Write(Utf8("\nMESSAGE=text\r\n\r\n"));

        ms.Write(Utf8("__CURSOR=s=4\nMESSAGE=last without separator"));
        return ms.ToArray();
    }

    private static readonly string[] JournalExpected =
    [
        "service started",
        "line one\nline two ü",
        "a\nb=c",
        "text",
        "last without separator",
    ];

    private static async Task<List<string>> ReadAll(LogReader reader, Stream stream)
    {
        using (stream)
        {
            var result = new List<string>();
            await foreach (var message in reader.ReadAsync(stream))
            {
                result.Add(message);
            }

            return result;
        }
    }

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    private static byte[] Length(long value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        using var ms = new MemoryStream();
        foreach (var part in parts)
        {
            ms.Write(part);
        }

        return ms.ToArray();
    }

    private static IEnumerable<int> RandomSizes(int seed)
    {
        var random = new Random(seed);
        while (true)
        {
            yield return random.Next(1, 8);
        }
    }

    /// <summary>Read sizes that end exactly at each cut offset; the last read takes the rest.</summary>
    private static IEnumerable<int> SizesForCuts(params int[] cuts)
    {
        var previous = 0;
        foreach (var cut in cuts)
        {
            yield return cut - previous;
            previous = cut;
        }
    }

    /// <summary>
    /// Returns reads limited by the next value of <c>sizes</c> (1..7 bytes in the random case); once the sizes
    /// run out, reads are limited only by the caller's buffer.
    /// </summary>
    private sealed class SplitStream(byte[] data, IEnumerable<int> sizes) : Stream
    {
        private readonly IEnumerator<int> _sizes = sizes.GetEnumerator();
        private int _position;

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

        public override int Read(byte[] buffer, int offset, int count) => Take(buffer.AsSpan(offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Take(buffer.Span));

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _sizes.Dispose();
            }

            base.Dispose(disposing);
        }

        private int Take(Span<byte> destination)
        {
            var count = Math.Min(destination.Length, data.Length - _position);
            if (count == 0)
            {
                return 0;
            }

            if (_sizes.MoveNext())
            {
                count = Math.Min(count, _sizes.Current);
            }

            data.AsSpan(_position, count).CopyTo(destination);
            _position += count;
            return count;
        }
    }
}
