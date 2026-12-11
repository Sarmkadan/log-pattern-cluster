// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Text;

namespace LogPatternCluster.Tests;

public class LogReaderBomTests
{
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private static async Task<List<string>> ReadAll(LogReader reader, Stream stream)
    {
        var result = new List<string>();
        await foreach (var message in reader.ReadAsync(stream))
        {
            result.Add(message);
        }

        return result;
    }

    private static async Task<List<string>> ReadAll(LogReader reader, byte[] data)
    {
        using var stream = new MemoryStream(data);
        return await ReadAll(reader, stream);
    }

    private static byte[] Concat(byte[] prefix, byte[] body) => [.. prefix, .. body];

    [Fact]
    public async Task Plain_Utf8BomIsStripped()
    {
        var lines = await ReadAll(new LogReader(), Concat(Utf8Bom, Encoding.UTF8.GetBytes("one\ntwo\n")));
        Assert.Equal(["one", "two"], lines);
        Assert.Equal('o', lines[0][0]);
    }

    [Fact]
    public async Task Json_Utf8BomDoesNotBreakFirstRecord()
    {
        var reader = new LogReader(LogFormat.JsonLines, "message");
        var lines = await ReadAll(reader, Concat(Utf8Bom, Encoding.UTF8.GetBytes("{\"message\":\"hi\"}\n")));
        Assert.Equal(["hi"], lines);
        Assert.Equal(0, reader.MalformedRecords);
    }

    [Fact]
    public async Task Plain_BomOnlyStreamYieldsNothing()
    {
        var lines = await ReadAll(new LogReader(), Utf8Bom);
        Assert.Empty(lines);
    }

    [Fact]
    public async Task Plain_BomSplitAcrossReadsIsStripped()
    {
        using var stream = new OneByteStream(Concat(Utf8Bom, Encoding.UTF8.GetBytes("one\ntwo\n")));
        var lines = await ReadAll(new LogReader(), stream);
        Assert.Equal(["one", "two"], lines);
        Assert.Equal('o', lines[0][0]);
    }

    [Fact]
    public async Task Plain_TwoByteInputWithoutNewlineIsKept()
    {
        var bytes = "ab"u8.ToArray();

        Assert.Equal(["ab"], await ReadAll(new LogReader(), bytes));

        using var stream = new OneByteStream(bytes);
        Assert.Equal(["ab"], await ReadAll(new LogReader(), stream));
    }

    [Fact]
    public async Task Plain_EmptyStreamYieldsNothing()
    {
        var lines = await ReadAll(new LogReader(), []);
        Assert.Empty(lines);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xFE })]
    [InlineData(new byte[] { 0xFE, 0xFF })]
    public async Task Utf16BomIsRejected(byte[] prefix)
    {
        var body = new byte[20];
        var data = Concat(prefix, body);

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAll(new LogReader(), data));
        Assert.Contains("UTF-16", ex.Message);
    }

    [Fact]
    public async Task Top_Utf16FileExitsWith1()
    {
        var dir = Directory.CreateTempSubdirectory("logclust-bom-").FullName;
        try
        {
            var path = Path.Combine(dir, "app.log");
            File.WriteAllBytes(path, Concat(Encoding.Unicode.GetPreamble(), Encoding.Unicode.GetBytes("a b\n")));

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = await new Commands(stdout, stderr).RunAsync(["top", path]);

            Assert.Equal(1, code);
            Assert.Contains("UTF-16", stderr.ToString());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private sealed class OneByteStream(byte[] data) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= data.Length || count == 0)
            {
                return 0;
            }

            buffer[offset] = data[_position++];
            return 1;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= data.Length || buffer.IsEmpty)
            {
                return ValueTask.FromResult(0);
            }

            buffer.Span[0] = data[_position++];
            return ValueTask.FromResult(1);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
