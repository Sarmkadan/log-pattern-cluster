// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster;

/// <summary>Pipes messages through the <see cref="Masker"/> into a <see cref="DrainTree"/>.</summary>
public sealed class TemplateMiner
{
    private readonly Masker _masker;
    private readonly DrainTree _tree;
    private readonly TimeProvider _time;

    /// <summary>Creates a miner.</summary>
    public TemplateMiner(DrainOptions? options = null, Masker? masker = null, TimeProvider? time = null)
    {
        _masker = masker ?? new Masker();
        _tree = new DrainTree(options);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Total lines processed so far.</summary>
    public long TotalLines => _tree.TotalLines;

    /// <summary>
    /// Adds one raw message. Blank messages are ignored. Only the first non-blank line of a multi-line
    /// message is clustered and kept as its sample, so stack traces do not split one error into many templates.
    /// </summary>
    public void Add(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var head = FirstLine(message);
        _tree.Add(_masker.Mask(head), head);
    }

    private static string FirstLine(string message)
    {
        if (message.AsSpan().IndexOfAny('\r', '\n') < 0)
        {
            return message;
        }

        var rest = message.AsSpan();
        while (true)
        {
            var end = rest.IndexOfAny('\r', '\n');
            var line = end < 0 ? rest : rest[..end];
            if (!line.Trim().IsEmpty)
            {
                return line.TrimEnd().ToString();
            }

            if (end < 0)
            {
                return string.Empty;
            }

            rest = rest[(end + 1)..];
        }
    }

    /// <summary>Consumes an asynchronous message stream.</summary>
    public async Task MineAsync(IAsyncEnumerable<string> messages, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        await foreach (var message in messages.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            Add(message);
        }
    }

    /// <summary>Builds a snapshot of the templates mined so far.</summary>
    public TemplateSnapshot Snapshot(string source) =>
        new(source, _time.GetUtcNow(), _tree.TotalLines, _tree.GetTemplates());
}
