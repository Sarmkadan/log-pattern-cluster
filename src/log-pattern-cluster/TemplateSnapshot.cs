// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster;

/// <summary>The outcome of mining one log source: the templates plus metadata needed for later comparison.</summary>
/// <param name="Source">Input path or label.</param>
/// <param name="CreatedUtc">When the snapshot was produced.</param>
/// <param name="TotalLines">Number of messages that were clustered.</param>
/// <param name="Templates">Templates ordered by descending count.</param>
public sealed record TemplateSnapshot(string Source, DateTimeOffset CreatedUtc, long TotalLines, IReadOnlyList<Template> Templates)
{
    /// <summary>Returns the template with the given pattern, or null.</summary>
    public Template? FindByPattern(string pattern) => Templates.FirstOrDefault(t => t.Pattern == pattern);
}
