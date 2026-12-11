// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Globalization;

namespace LogPatternCluster;

/// <summary>Raised for invalid command-line usage; the CLI prints the message and exits with code 2.</summary>
public sealed class UsageException(string message) : Exception(message);

/// <summary>Minimal command-line parser: a command, positional arguments and <c>--option value</c> pairs.</summary>
public sealed class CliArguments
{
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["-o"] = "--output",
        ["-n"] = "--top",
        ["-f"] = "--format",
    };

    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal) { "--help", "-h" };

    private readonly Dictionary<string, string> _options;
    private readonly HashSet<string> _used = new(StringComparer.Ordinal);
    private int _maxRequired = -1;

    private CliArguments(string command, List<string> positionals, Dictionary<string, string> options)
    {
        Command = command;
        Positionals = positionals;
        _options = options;
    }

    /// <summary>The sub-command (mine, diff, top, help).</summary>
    public string Command { get; }

    /// <summary>Positional arguments after the command.</summary>
    public IReadOnlyList<string> Positionals { get; }

    /// <summary>Parses raw arguments.</summary>
    public static CliArguments Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0)
        {
            return new CliArguments("help", [], new Dictionary<string, string>(StringComparer.Ordinal));
        }

        var positionals = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg == "--")
            {
                positionals.AddRange(args.Skip(i + 1));
                break;
            }

            if (arg.Length > 1 && arg[0] == '-' && !IsNumber(arg))
            {
                var name = arg;
                string? value = null;
                var eq = arg.IndexOf('=', StringComparison.Ordinal);
                if (eq > 0)
                {
                    name = arg[..eq];
                    value = arg[(eq + 1)..];
                }

                name = Aliases.GetValueOrDefault(name, name);
                if (Flags.Contains(name))
                {
                    options["--help"] = "true";
                    continue;
                }

                if (value is null)
                {
                    if (i + 1 >= args.Count)
                    {
                        throw new UsageException($"Option {name} requires a value.");
                    }

                    var next = args[i + 1];
                    if (next.Length > 1 && next[0] == '-' && !IsNumber(next))
                    {
                        throw new UsageException($"Option {name} requires a value, got option '{next}'.");
                    }

                    value = args[++i];
                }

                if (options.ContainsKey(name))
                {
                    throw new UsageException($"Option {name} was given more than once.");
                }

                options[name] = value;
            }
            else
            {
                positionals.Add(arg);
            }
        }

        return new CliArguments(args[0], positionals, options);
    }

    /// <summary>True when --help was given.</summary>
    public bool WantsHelp => _options.ContainsKey("--help");

    /// <summary>Returns a string option or the default.</summary>
    public string? GetString(string name, string? fallback = null)
    {
        _used.Add(name);
        return _options.GetValueOrDefault(name, fallback!);
    }

    /// <summary>Returns a numeric option or the default.</summary>
    public double GetDouble(string name, double fallback)
    {
        var raw = GetString(name);
        if (raw is null)
        {
            return fallback;
        }

        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new UsageException($"Option {name} expects a number, got '{raw}'.");
    }

    /// <summary>Returns an integer option or the default.</summary>
    public int GetInt(string name, int fallback)
    {
        var raw = GetString(name);
        if (raw is null)
        {
            return fallback;
        }

        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new UsageException($"Option {name} expects an integer, got '{raw}'.");
    }

    /// <summary>Fails if any option was supplied that no command consumed. It also rejects positional arguments beyond the highest index passed to <see cref="Require"/>.</summary>
    public void EnsureNoUnknownOptions()
    {
        var unknown = _options.Keys.Where(k => k != "--help" && !_used.Contains(k)).ToList();
        if (unknown.Count > 0)
        {
            throw new UsageException($"Unknown option(s) for '{Command}': {string.Join(", ", unknown)}.");
        }

        if (Positionals.Count > _maxRequired + 1)
        {
            throw new UsageException($"Unexpected argument '{Positionals[_maxRequired + 1]}' for '{Command}'.");
        }
    }

    /// <summary>Returns the positional at <paramref name="index"/> or throws a usage error.</summary>
    public string Require(int index, string what)
    {
        _maxRequired = Math.Max(_maxRequired, index);
        return index < Positionals.Count ? Positionals[index] : throw new UsageException($"Missing {what}.");
    }

    private static bool IsNumber(string arg) =>
        double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
}
