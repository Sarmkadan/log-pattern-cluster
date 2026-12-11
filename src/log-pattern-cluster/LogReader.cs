// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace LogPatternCluster;

/// <summary>
/// Streams log messages out of a <see cref="Stream"/> through a <see cref="PipeReader"/>,
/// so only the current buffer segment is held in memory regardless of file size.
/// </summary>
public sealed class LogReader
{
    private const string JournalMessageField = "MESSAGE";

    private readonly LogFormat _format;
    private readonly string[] _jsonPath;
    private readonly int _maxLineBytes;
    private string? _literalKey;

    /// <summary>Creates a reader.</summary>
    /// <param name="format">Input format.</param>
    /// <param name="messageField">JSON field (dotted path allowed, e.g. <c>log.msg</c>) holding the message.</param>
    /// <param name="maxLineBytes">Lines longer than this are truncated to keep memory bounded.</param>
    public LogReader(LogFormat format = LogFormat.Plain, string messageField = "message", int maxLineBytes = 64 * 1024)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageField);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLineBytes, 16);
        _format = format;
        _jsonPath = messageField.Split('.');
        _maxLineBytes = maxLineBytes;
    }

    /// <summary>Number of JSON lines that could not be parsed or lacked the message field (they fall back to the raw line).</summary>
    public long MalformedRecords { get; private set; }

    /// <summary>Reads all messages from <paramref name="stream"/>.</summary>
    public async IAsyncEnumerable<string> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var pipe = PipeReader.Create(stream, new StreamPipeReaderOptions(bufferSize: 64 * 1024, leaveOpen: true));
        var batch = new List<string>();
        var journal = new JournalState();
        var startChecked = false;
        try
        {
            while (true)
            {
                var result = await pipe.ReadAsync(cancellationToken).ConfigureAwait(false);
                var buffer = result.Buffer;
                if (!startChecked)
                {
                    if (buffer.Length < 3 && !result.IsCompleted)
                    {
                        pipe.AdvanceTo(buffer.Start, buffer.End);
                        continue;
                    }

                    CheckByteOrderMark(ref buffer);
                    startChecked = true;
                }

                var consumed = Parse(ref buffer, result.IsCompleted, batch, journal);
                pipe.AdvanceTo(consumed, buffer.End);

                foreach (var message in batch)
                {
                    yield return message;
                }

                batch.Clear();
                if (result.IsCompleted)
                {
                    if (journal.Message is not null)
                    {
                        yield return journal.Message;
                    }

                    break;
                }
            }
        }
        finally
        {
            await pipe.CompleteAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Reads all messages from a file path, or standard input when the path is <c>-</c>.</summary>
    public async IAsyncEnumerable<string> ReadFileAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var stream = path == "-"
            ? Console.OpenStandardInput()
            : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (stream.ConfigureAwait(false))
        {
            await foreach (var message in ReadAsync(stream, cancellationToken).ConfigureAwait(false))
            {
                yield return message;
            }
        }
    }

    private SequencePosition Parse(ref ReadOnlySequence<byte> buffer, bool completed, List<string> output, JournalState journal)
    {
        var reader = new SequenceReader<byte>(buffer);
        while (true)
        {
            if (journal.SkipBytes > 0)
            {
                // Discarding the body of a binary field; it may span several buffers.
                var skip = Math.Min(journal.SkipBytes, reader.Remaining);
                reader.Advance(skip);
                journal.SkipBytes -= skip;
                if (journal.SkipBytes > 0)
                {
                    return buffer.End;
                }
            }

            var lineStart = reader.Position;
            if (!reader.TryReadTo(out ReadOnlySequence<byte> line, (byte)'\n'))
            {
                if (journal.SkipUntilNewline)
                {
                    // Still inside the discarded remainder of an overlong line.
                    if (completed)
                    {
                        journal.SkipUntilNewline = false;
                    }

                    return buffer.End;
                }

                if (completed && reader.Remaining > 0)
                {
                    var tail = buffer.Slice(reader.Position);
                    HandleLine(tail, output, journal);
                    return buffer.End;
                }

                if (reader.Remaining > _maxLineBytes)
                {
                    // Overlong line without newline yet: emit the truncated prefix and skip to the next newline later.
                    var rest = buffer.Slice(reader.Position);
                    var prefix = rest.Slice(0, CutPoint(rest, _maxLineBytes));
                    HandleLine(prefix, output, journal);
                    journal.SkipUntilNewline = true;
                    return buffer.End;
                }

                return lineStart;
            }

            if (journal.SkipUntilNewline)
            {
                journal.SkipUntilNewline = false;
                continue;
            }

            var content = TrimCarriageReturn(line);
            if (_format == LogFormat.Journal && IsBinaryFieldHeader(content))
            {
                if (!reader.TryReadLittleEndian(out long size))
                {
                    if (completed)
                    {
                        return buffer.End;
                    }

                    return lineStart;
                }

                if (size < 0 || size == long.MaxValue)
                {
                    // Corrupt size: the stream is out of sync, so discard the rest of it.
                    journal.SkipBytes = long.MaxValue;
                    continue;
                }

                var name = Decode(content);
                if (name != JournalMessageField || size > _maxLineBytes)
                {
                    // Only MESSAGE is used; any other or oversized field is skipped without buffering it.
                    journal.SkipBytes = size + 1;
                    continue;
                }

                var terminated = reader.Remaining >= size + 1;
                if (!terminated && (!completed || reader.Remaining < size))
                {
                    return completed ? buffer.End : lineStart;
                }

                // At EOF the trailing newline may be missing; a complete body is still the field value.
                var data = buffer.Slice(reader.Position, size);
                reader.Advance(Math.Min(size + 1, reader.Remaining));
                journal.Message = Decode(data);
                continue;
            }

            HandleLine(Truncate(line), output, journal);
        }
    }

    private ReadOnlySequence<byte> Truncate(ReadOnlySequence<byte> data) =>
        data.Length > _maxLineBytes ? data.Slice(0, CutPoint(data, _maxLineBytes)) : data;

    /// <summary>
    /// Returns the largest length not above <paramref name="max"/> that does not end inside a UTF-8 sequence,
    /// or <c>data.Length</c> when the data is already no longer than <paramref name="max"/>.
    /// Malformed bytes are left as they are.
    /// </summary>
    private static int CutPoint(ReadOnlySequence<byte> data, int max)
    {
        if (data.Length <= max)
        {
            return (int)data.Length;
        }

        // Window of up to three bytes before max plus the byte at max, the first byte that would be excluded.
        var from = Math.Max(0, max - 3);
        Span<byte> window = stackalloc byte[4];
        window = window[..(max + 1 - from)];
        data.Slice(from, window.Length).CopyTo(window);
        if ((window[^1] & 0xC0) != 0x80)
        {
            return max;
        }

        for (var k = window.Length - 2; k >= 0; k--)
        {
            if ((window[k] & 0xC0) == 0x80)
            {
                continue;
            }

            // A lead byte starts a sequence that continues past max, so the cut moves before it.
            return (window[k] & 0xC0) == 0xC0 ? from + k : max;
        }

        return max;
    }

    private static bool IsBinaryFieldHeader(ReadOnlySequence<byte> line) =>
        !line.IsEmpty && line.PositionOf((byte)'=') is null;

    private static ReadOnlySequence<byte> TrimCarriageReturn(ReadOnlySequence<byte> line) =>
        !line.IsEmpty && line.Slice(line.Length - 1).FirstSpan[0] == (byte)'\r' ? line.Slice(0, line.Length - 1) : line;

    private void HandleLine(ReadOnlySequence<byte> line, List<string> output, JournalState journal)
    {
        line = TrimCarriageReturn(line);

        switch (_format)
        {
            case LogFormat.Plain:
                if (!line.IsEmpty)
                {
                    output.Add(Decode(line));
                }

                break;
            case LogFormat.JsonLines:
                if (!line.IsEmpty)
                {
                    output.Add(ExtractJsonMessage(line));
                }

                break;
            case LogFormat.Journal:
                if (line.IsEmpty)
                {
                    if (journal.Message is not null)
                    {
                        output.Add(journal.Message);
                    }

                    journal.Message = null;
                    break;
                }

                var text = Decode(line);
                if (text.StartsWith(JournalMessageField + "=", StringComparison.Ordinal))
                {
                    journal.Message = text[(JournalMessageField.Length + 1)..];
                }

                break;
        }
    }

    private string ExtractJsonMessage(ReadOnlySequence<byte> line)
    {
        try
        {
            var reader = new Utf8JsonReader(line);
            using var doc = JsonDocument.ParseValue(ref reader);
            var element = doc.RootElement;
            _literalKey ??= string.Join('.', _jsonPath);
            if (_jsonPath.Length > 1 && element.ValueKind == JsonValueKind.Object && element.TryGetProperty(_literalKey, out var literal))
            {
                element = literal;
            }
            else
            {
                foreach (var part in _jsonPath)
                {
                    if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(part, out element))
                    {
                        MalformedRecords++;
                        return Decode(line);
                    }
                }
            }

            return element.ValueKind == JsonValueKind.String ? element.GetString() ?? string.Empty : element.GetRawText();
        }
        catch (JsonException)
        {
            MalformedRecords++;
            return Decode(line);
        }
        catch (InvalidOperationException)
        {
            // GetString() throws for a string with an unpaired UTF-16 surrogate escape (e.g. "\ud800").
            MalformedRecords++;
            return Decode(line);
        }
    }

    private static string Decode(ReadOnlySequence<byte> bytes) => Encoding.UTF8.GetString(bytes);

    private static void CheckByteOrderMark(ref ReadOnlySequence<byte> buffer)
    {
        Span<byte> head = stackalloc byte[3];
        var prefix = buffer.Slice(0, Math.Min(3, buffer.Length));
        prefix.CopyTo(head);
        head = head[..(int)prefix.Length];

        if (head.Length >= 2 && ((head[0] == 0xFF && head[1] == 0xFE) || (head[0] == 0xFE && head[1] == 0xFF)))
        {
            throw new InvalidDataException("Input looks like UTF-16 text; logclust expects UTF-8. Convert it first, for example: iconv -f UTF-16 -t UTF-8 in.log > out.log");
        }

        if (head.Length == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)
        {
            buffer = buffer.Slice(3);
        }
    }

    private sealed class JournalState
    {
        public string? Message { get; set; }

        public bool SkipUntilNewline { get; set; }

        /// <summary>Bytes still to discard (binary field body plus its trailing newline) before parsing resumes.</summary>
        public long SkipBytes { get; set; }
    }
}
