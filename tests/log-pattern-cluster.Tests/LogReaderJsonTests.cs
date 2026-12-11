// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Text;

namespace LogPatternCluster.Tests;

public class LogReaderJsonTests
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
    public async Task Json_LoneSurrogateEscapeFallsBackToRawLine()
    {
        var reader = new LogReader(LogFormat.JsonLines, "message");
        var lines = await ReadAll(reader, Utf8("{\"message\":\"bad \\ud800 x\"}\n{\"message\":\"ok\"}\n"));

        Assert.Equal(2, lines.Count);
        Assert.Equal("ok", lines[1]);
        Assert.Equal(1, reader.MalformedRecords);
    }

    [Fact]
    public async Task Json_LiteralDottedKeyIsFound()
    {
        var reader = new LogReader(LogFormat.JsonLines, "error.message");
        var lines = await ReadAll(reader, Utf8("{\"error.message\":\"boom\"}\n"));

        Assert.Equal(["boom"], lines);
        Assert.Equal(0, reader.MalformedRecords);
    }

    [Fact]
    public async Task Json_LiteralKeyWinsOverNestedPath()
    {
        var lines = await ReadAll(new LogReader(LogFormat.JsonLines, "a.b"), Utf8("{\"a.b\":\"flat\",\"a\":{\"b\":\"nested\"}}\n"));
        Assert.Equal(["flat"], lines);
    }

    [Fact]
    public async Task Json_NestedPathStillWorks()
    {
        var lines = await ReadAll(new LogReader(LogFormat.JsonLines, "a.b"), Utf8("{\"a\":{\"b\":\"nested\"}}\n"));
        Assert.Equal(["nested"], lines);
    }

    [Fact]
    public async Task Json_RandomBytesNeverThrow()
    {
        var random = new Random(1234);
        var lineList = new List<byte[]>();
        for (var i = 0; i < 2_000; i++)
        {
            var bytes = new byte[random.Next(1, 201)];
            random.NextBytes(bytes);
            for (var j = 0; j < bytes.Length; j++)
            {
                if (bytes[j] is 0x0A or 0x0D)
                {
                    bytes[j] = 0x20;
                }
            }

            lineList.Add(bytes);
        }

        var data = new List<byte>();
        for (var i = 0; i < lineList.Count; i++)
        {
            if (i > 0)
            {
                data.Add((byte)'\n');
            }

            data.AddRange(lineList[i]);
        }

        var lines = await ReadAll(new LogReader(LogFormat.JsonLines, "message"), data.ToArray());
        Assert.Equal(2_000, lines.Count);
    }

    [Fact]
    public async Task Json_DeeplyNestedLineFallsBack()
    {
        var raw = new string('[', 200);
        var lines = await ReadAll(new LogReader(LogFormat.JsonLines, "message"), Utf8(raw + "\n"));

        Assert.Equal([raw], lines);
    }
}
