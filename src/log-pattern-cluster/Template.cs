// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text;

namespace LogPatternCluster;

/// <summary>A mined log template.</summary>
/// <param name="Id">Stable identifier derived from the pattern, so the same pattern gets the same id across runs.</param>
/// <param name="Pattern">Token pattern with <c>&lt;*&gt;</c> for variable positions.</param>
/// <param name="Count">Number of log lines that matched the template.</param>
/// <param name="Samples">A few raw lines that matched, for context.</param>
public sealed record Template(string Id, string Pattern, long Count, IReadOnlyList<string> Samples)
{
    /// <summary>Computes the stable id for a pattern.</summary>
    public static string IdFor(string pattern)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(pattern));
        return Convert.ToHexStringLower(hash.AsSpan(0, 6));
    }
}
