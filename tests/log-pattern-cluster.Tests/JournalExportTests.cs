// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Buffers.Binary;
using System.Text;

namespace LogPatternCluster.Tests;

/// <summary>Pins journalctl export parsing for realistic multi-entry streams.</summary>
public class JournalExportTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(4096)]
    public async Task ManyEntries_AllMessagesInOrder(int chunk)
    {
        var data = Array.Empty<byte>();
        var expected = new List<string>();
        for (var i = 0; i < 500; i++)
        {
            if (i % 10 == 0)
            {
                var text = $"binary {i}\nünï 😀";
                expected.Add(text);
                data = [.. data, .. Entry(("__CURSOR", $"s={i}", null), ("MESSAGE", null, Utf8(text)))];
            }
            else
            {
                var text = $"text message {i} with ünïcödé";
                expected.Add(text);
                data = [.. data, .. Entry(("__CURSOR", $"s={i}", null), ("PRIORITY", "6", null), ("MESSAGE", text, null))];
            }
        }

        Assert.Equal(expected, await ReadMessages(data));
        Assert.Equal(expected, await ReadMessages(data, maxChunk: chunk));
    }

    [Fact]
    public async Task BinaryMessageWithEmbeddedNewlines_IsOneMessage()
    {
        var data = Entry(("__CURSOR", "s=1", null), ("MESSAGE", null, Utf8("line1\nline2")), ("PRIORITY", "6", null));

        Assert.Equal(["line1\nline2"], await ReadMessages(data));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task LastEntryWithoutTrailingBlankLine_IsEmitted(int bytesRemoved)
    {
        // Entry() ends with "\n\n"; dropping one or both bytes leaves the final MESSAGE line unterminated or without its blank separator.
        var full = Entry(("MESSAGE", "last", null));
        var data = full[..^bytesRemoved];

        Assert.Equal(["last"], await ReadMessages(data));
        Assert.Equal(["last"], await ReadMessages(data, maxChunk: 1));
    }

    [Fact]
    public async Task CrLfInTextValue_TrailingCarriageReturnIsRemovedOnce()
    {
        // Current behaviour: HandleLine strips exactly one trailing '\r' from each line, so "x\r\r\n" yields "x\r".
        var data = Utf8("MESSAGE=abc\r\n\r\nMESSAGE=x\r\r\n\r\n");

        Assert.Equal(["abc", "x\r"], await ReadMessages(data));
    }

    [Fact]
    public async Task MessageFieldOnlyExactCaseMatches()
    {
        var data = Entry(("message", "ignored lower", null))
            .Concat(Entry(("Message", "ignored mixed", null)))
            .Concat(Entry(("MESSAGE", "kept", null)))
            .ToArray();

        Assert.Equal(["kept"], await ReadMessages(data));
    }

    [Fact]
    public async Task OtherFieldsWithEqualsInValueDoNotConfuseParser()
    {
        var data = Entry(("_CMDLINE", "a=b=c", null), ("MESSAGE", "x=y", null), ("_EXE", "/usr/bin/a=b", null));

        Assert.Equal(["x=y"], await ReadMessages(data));
    }

    [Fact]
    public async Task EmptyMessageValue_ProducesEmptyStringOrIsSkipped()
    {
        // Current behaviour: "MESSAGE=" is emitted as an empty string, not skipped. TemplateMiner.Add ignores
        // blank messages, so the empty value is counted by the reader but never clustered.
        var data = Entry(("MESSAGE", "", null)).Concat(Entry(("MESSAGE", "after", null))).ToArray();

        var messages = await ReadMessages(data);
        Assert.Equal(["", "after"], messages);

        var miner = new TemplateMiner();
        foreach (var message in messages)
        {
            miner.Add(message);
        }

        Assert.Equal(1, miner.TotalLines);
    }

    [Fact]
    public async Task TruncatedBinaryFieldAtEof_DoesNotThrow()
    {
        // Declares 100 bytes but only 5 follow; the entry must be dropped and the earlier message kept.
        var data = Utf8("MESSAGE=before\n\n")
            .Concat(Utf8("MESSAGE\n"))
            .Concat(Length(100))
            .Concat(Utf8("short"))
            .ToArray();

        var messages = await ReadMessages(data);
        Assert.Equal(["before"], messages);

        Assert.Equal(["before"], await ReadMessages(data, maxChunk: 4));
    }

    [Fact]
    public async Task UnicodeMessage_Roundtrips()
    {
        var text = "Привет, мир 😀";
        var binary = "Привет\nмир 🚀";
        var data = Entry(("MESSAGE", text, null)).Concat(Entry(("MESSAGE", null, Utf8(binary)))).ToArray();

        Assert.Equal([text, binary], await ReadMessages(data));

        // One-byte reads split multi-byte UTF-8 sequences at every position.
        Assert.Equal([text, binary], await ReadMessages(data, maxChunk: 1));
    }

    [Fact]
    public async Task NegativeBinarySize_IsIgnored()
    {
        // 0xFF * 8 is -1 as a little-endian int64: the field is ignored and the stream is not parsed further.
        var data = Entry(("MESSAGE", "before", null))
            .Concat(Utf8("MESSAGE\n"))
            .Concat(Enumerable.Repeat((byte)0xFF, 8))
            .ToArray();

        Assert.Equal(["before"], await ReadMessages(data));
    }

    private static byte[] Entry(params (string Name, string? Text, byte[]? Binary)[] fields)
    {
        using var ms = new MemoryStream();
        foreach (var (name, text, binary) in fields)
        {
            if (binary is not null)
            {
                ms.Write(Utf8($"{name}\n"));
                ms.Write(Length(binary.Length));
                ms.Write(binary);
                ms.WriteByte((byte)'\n');
            }
            else
            {
                ArgumentNullException.ThrowIfNull(text);
                ms.Write(Utf8($"{name}={text}\n"));
            }
        }

        // Blank line terminates the entry.
        ms.WriteByte((byte)'\n');
        return ms.ToArray();
    }

    private static byte[] Length(long value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    private static async Task<List<string>> ReadMessages(byte[] data, int? maxChunk = null)
    {
        using Stream stream = maxChunk is int chunk ? new ChunkedReadStream(data, chunk) : new MemoryStream(data);
        var reader = new LogReader(LogFormat.Journal);
        var messages = new List<string>();
        await foreach (var message in reader.ReadAsync(stream))
        {
            messages.Add(message);
        }

        return messages;
    }

    /// <summary>Returns at most <c>maxChunk</c> bytes per read, so buffer boundaries fall at arbitrary offsets.</summary>
    private sealed class ChunkedReadStream(byte[] data, int maxChunk) : Stream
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
}
