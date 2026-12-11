// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster;

/// <summary>Tuning knobs of the Drain parse tree.</summary>
public sealed record DrainOptions
{
    /// <summary>Total tree depth including the root and length layers; must be at least 3.</summary>
    public int Depth { get; init; } = 4;

    /// <summary>Minimum fraction of equal tokens for a line to join an existing cluster (0..1).</summary>
    public double SimilarityThreshold { get; init; } = 0.4;

    /// <summary>Maximum children per internal node before tokens fall into the wildcard branch.</summary>
    public int MaxChildren { get; init; } = 100;

    /// <summary>Raw sample lines kept per template.</summary>
    public int MaxSamples { get; init; } = 3;

    /// <summary>
    /// Extra characters that separate tokens, in addition to Unicode whitespace. Delimiter characters are
    /// never part of a token, but templates still join tokens with a single space, so a delimiter does not
    /// appear in a pattern. Empty by default; null is rejected by <see cref="Validate"/>.
    /// </summary>
    public string ExtraDelimiters { get; init; } = "";

    /// <summary>Throws when an option is out of range.</summary>
    public void Validate()
    {
        if (Depth < 3)
        {
            throw new ArgumentOutOfRangeException(nameof(Depth), Depth, "Depth must be at least 3.");
        }

        if (SimilarityThreshold is < 0 or > 1 || double.IsNaN(SimilarityThreshold))
        {
            throw new ArgumentOutOfRangeException(nameof(SimilarityThreshold), SimilarityThreshold, "Similarity must be within 0..1.");
        }

        if (MaxChildren < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxChildren), MaxChildren, "MaxChildren must be positive.");
        }

        if (MaxSamples < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxSamples), MaxSamples, "MaxSamples must not be negative.");
        }

        ArgumentNullException.ThrowIfNull(ExtraDelimiters, nameof(ExtraDelimiters));
    }
}
