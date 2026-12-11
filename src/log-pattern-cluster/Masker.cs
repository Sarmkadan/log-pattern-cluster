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

    private readonly List<(Regex Pattern, string Replacement, string Source)> _extra;

    /// <summary>Creates a masker with optional additional user rules applied after the built-in ones.</summary>
    /// <exception cref="ArgumentException">A rule pattern is not a valid regex, or a replacement references a group the pattern does not define.</exception>
    public Masker(IEnumerable<(string Pattern, string Replacement)>? extraRules = null)
    {
        _extra = (extraRules ?? [])
            .Select((r, i) => CompileRule(r.Pattern, r.Replacement, i + 1))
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

            return m.Groups["unit"].Success ? Number + m.Groups["unit"].Value : Number;
        });

        for (var i = 0; i < _extra.Count; i++)
        {
            var (pattern, replacement, source) = _extra[i];
            try
            {
                masked = pattern.Replace(masked, replacement);
            }
            catch (RegexMatchTimeoutException ex)
            {
                throw new InvalidDataException(
                    $"Masking rule #{i + 1} '{source}' timed out on a message of {message.Length} characters.", ex);
            }
        }

        return masked;
    }

    private static (Regex Pattern, string Replacement, string Source) CompileRule(string pattern, string replacement, int index)
    {
        var regex = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        var numbers = regex.GetGroupNumbers();
        var names = regex.GetGroupNames();
        foreach (Match reference in ReplacementReference().Matches(replacement))
        {
            if (reference.Groups[1].Success)
            {
                continue;
            }

            var defined = reference.Groups[2].Success
                ? numbers.Contains(int.Parse(reference.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture))
                : int.TryParse(reference.Groups[3].Value, out var number)
                    ? numbers.Contains(number)
                    : names.Contains(reference.Groups[3].Value);
            if (!defined)
            {
                throw new ArgumentException(
                    $"Masking rule #{index} '{pattern}' has replacement '{replacement}' that references '{reference.Value}', which the pattern does not define.");
            }
        }

        return (regex, replacement, pattern);
    }

    // Order matters: earlier alternatives win, so timestamps and GUIDs are recognised before their digits are.
    // Rules:
    // - A bare HH:MM:SS is not a timestamp (it is indistinguishable from a duration); only dated forms are.
    // - A dotted quad preceded by version/ver/rev/build, or followed by a fifth component, is not an IP.
    // - A compressed IPv6 address ("::") must contain a digit, so "a:b::" and "std::" are not addresses.
    // - A number may carry a glued time or size unit, which is kept after the placeholder ("<NUM>ms").
    [GeneratedRegex(
        @"(?<ts>\b\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:[.,]\d+)?(?:Z|[+-]\d{2}:?\d{2})?|\b(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec) [ \d]\d \d{2}:\d{2}:\d{2}\b)"
        + @"|(?<guid>\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b)"
        + @"|(?<ip>(?<![\w.])(?<!(?i:version|ver|rev|build)[\s:=]+)(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?::\d{1,5})?(?![\w]|\.\d)"
        + @"|(?<![\w:])(?:[0-9a-fA-F]{1,4}:){7}[0-9a-fA-F]{1,4}(?![\w:])"
        + @"|(?<![\w:])(?=[0-9a-fA-F:]*\d)(?:(?:[0-9a-fA-F]{1,4}:){1,6}|:):(?:[0-9a-fA-F]{1,4}(?::[0-9a-fA-F]{1,4})*)?(?![\w:]))"
        + @"|(?<hex>\b0[xX][0-9a-fA-F]+\b|\b(?=[0-9a-fA-F]*\d)(?=[0-9a-fA-F]*[a-fA-F])[0-9a-fA-F]{8,}\b)"
        + @"|(?<num>(?<![\w.])[-+]?\d+(?:\.\d+)?(?<unit>ns|us|ms|s|m|h|d|B|KB|MB|GB|TB)?(?!\w|\.\d))",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex Combined();

    // Replacement references: "$$" is a literal dollar, "$<digit>" and "${name}" name a group.
    [GeneratedRegex(@"\$(?:(\$)|([0-9])|\{(\w+)\})")]
    private static partial Regex ReplacementReference();
}
