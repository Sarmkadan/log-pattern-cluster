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
