// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Text.RegularExpressions;

namespace LogPatternCluster;

/// <summary>
/// Replaces variable fragments (timestamps, GUIDs, IP addresses, hex values and numbers) with
/// placeholders before clustering so that Drain sees stable tokens.
/// </summary>
public sealed partial class Masker
{
    /// <summary>Placeholder for timestamps.</summary>
    public const string Timestamp = "<TS>";

    /// <summary>Placeholder for GUIDs.</summary>
    public const string GuidToken = "<GUID>";

    /// <summary>Placeholder for IPv4/IPv6 addresses.</summary>
    public const string Ip = "<IP>";

    /// <summary>Placeholder for hexadecimal values.</summary>
    public const string Hex = "<HEX>";

    /// <summary>Placeholder for numbers.</summary>
    public const string Number = "<NUM>";

    private readonly IReadOnlyList<(Regex Pattern, string Replacement)> _extra;

    /// <summary>Creates a masker with optional additional user rules applied after the built-in ones.</summary>
    public Masker(IEnumerable<(string Pattern, string Replacement)>? extraRules = null)
    {
        _extra = (extraRules ?? [])
            .Select(r => (new Regex(r.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), r.Replacement))
            .ToList();
    }

    /// <summary>Masks a single message.</summary>
    public string Mask(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var masked = Combined().Replace(message, static m =>
        {
            if (m.Groups["ts"].Success)
            {
                return Timestamp;
            }

            if (m.Groups["guid"].Success)
            {
                return GuidToken;
            }

            if (m.Groups["ip"].Success)
            {
                return Ip;
            }

            if (m.Groups["hex"].Success)
            {
                return Hex;
            }

            return Number;
        });

        foreach (var (pattern, replacement) in _extra)
        {
            masked = pattern.Replace(masked, replacement);
        }

        return masked;
    }

    // Order matters: earlier alternatives win, so timestamps and GUIDs are recognised before their digits are.
    [GeneratedRegex(
        @"(?<ts>\b\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:[.,]\d+)?(?:Z|[+-]\d{2}:?\d{2})?|\b\d{2}:\d{2}:\d{2}(?:[.,]\d+)?\b|\b(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec) [ \d]\d \d{2}:\d{2}:\d{2}\b)"
        + @"|(?<guid>\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b)"
        + @"|(?<ip>\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?::\d{1,5})?\b|(?<![\w:])(?:[0-9a-fA-F]{1,4}:){7}[0-9a-fA-F]{1,4}(?![\w:])|(?<![\w:])(?:[0-9a-fA-F]{1,4}:){1,6}:(?:[0-9a-fA-F]{1,4}(?::[0-9a-fA-F]{1,4})*)?(?![\w:]))"
        + @"|(?<hex>\b0[xX][0-9a-fA-F]+\b|\b(?=[0-9a-fA-F]*\d)(?=[0-9a-fA-F]*[a-fA-F])[0-9a-fA-F]{8,}\b)"
        + @"|(?<num>(?<![\w.])[-+]?\d+(?:\.\d+)?(?![\w.]))",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex Combined();
}
