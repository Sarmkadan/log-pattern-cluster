// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster;

/// <summary>Input formats understood by <see cref="LogReader"/>.</summary>
public enum LogFormat
{
    /// <summary>One message per line.</summary>
    Plain,

    /// <summary>One JSON object per line; the message is taken from a configurable field.</summary>
    JsonLines,

    /// <summary>The journalctl export format (<c>journalctl -o export</c>).</summary>
    Journal,
}

/// <summary>Helpers for parsing <see cref="LogFormat"/> names on the command line.</summary>
public static class LogFormatParser
{
    /// <summary>Parses a user-supplied format name.</summary>
    public static LogFormat Parse(string value) => value.ToUpperInvariant() switch
    {
        "PLAIN" or "TEXT" => LogFormat.Plain,
        "JSON" or "JSONL" or "JSONLINES" => LogFormat.JsonLines,
        "JOURNAL" or "JOURNALD" or "EXPORT" => LogFormat.Journal,
        _ => throw new ArgumentException($"Unknown log format '{value}'. Use plain, json or journal.", nameof(value)),
    };
}
