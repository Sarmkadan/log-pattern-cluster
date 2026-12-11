// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Globalization;

namespace LogPatternCluster.Tests;

/// <summary>Seeded fuzz and property checks for <see cref="CliArguments"/>; no external fuzzing library.</summary>
public sealed class CliArgumentsFuzzTests
{
    private static readonly int[] Seeds = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
    private const int CommandLinesPerSeed = 2000;
    private const int MaxArguments = 8;

    private static readonly string[] Commands = ["mine", "top", "diff", "help"];
    private static readonly string[] OptionNames =
        ["-o", "--output", "-n", "--top", "-f", "--format", "--field", "--min-ratio", "--depth"];
    private static readonly string[] CanonicalNames =
        ["--output", "--top", "--format", "--field", "--min-ratio", "--depth"];
    private static readonly string[] Flags = ["-h", "--help"];
    private static readonly string[] EqualsForms = ["--top=5", "-n=7", "--format=json", "--field=a=b", "-x=", "--="];
    private static readonly string[] TrickyTokens =
        ["-", "--", "-5", "-1e3", ".5", "-.5", "1e400", "-Infinity", "NaN", "=", "", " ", "-é", "--тест"];
    private static readonly string[] PlainValues = ["a.log", "x.json", "runs.db#r1"];

    private static readonly string[] Vocabulary =
        [.. Commands, .. OptionNames, .. Flags, .. EqualsForms, .. TrickyTokens, .. PlainValues];

    /// <summary>Values that never start with '-', so they are always consumed as an option value.</summary>
    private static readonly string[] NonDashValues =
        ["a.log", "x.json", "runs.db#r1", "", " ", "=", "a=b", "é", "тест", "5", "2.5", "NaN", "Infinity", ".5", "1e3", "json"];

    private static readonly string[] PlainTokens = [.. Commands, .. PlainValues, "", " ", "=", "é", "тест", "1e3"];

    public static IEnumerable<object[]> ValueOptions() => OptionNames.Select(o => new object[] { o });

    [Fact]
    public void Parse_NeverThrowsAnythingButUsageException()
    {
        foreach (var (seed, iteration, args) in GeneratedCommandLines())
        {
            try
            {
                CliArguments.Parse(args);
            }
            catch (UsageException)
            {
            }
            catch (Exception ex)
            {
                Assert.Fail($"seed {seed} #{iteration}: Parse threw {ex.GetType().FullName}: {ex.Message}. Arguments: {Show(args)}");
            }
        }
    }

    [Fact]
    public void Getters_NeverThrowAnythingButUsageException()
    {
        foreach (var (seed, iteration, args) in GeneratedCommandLines())
        {
            var context = $"seed {seed} #{iteration}, arguments {Show(args)}";
            CliArguments? parsed = TryParse(args);
            if (parsed is null)
            {
                continue;
            }

            foreach (var name in OptionNames.Concat(Flags))
            {
                ExpectOnlyUsageException(() => parsed.GetString(name), $"GetString({name})", context);
                ExpectOnlyUsageException(() => parsed.GetInt(name, 0), $"GetInt({name})", context);
                ExpectOnlyUsageException(() => parsed.GetDouble(name, 0), $"GetDouble({name})", context);
            }

            ExpectOnlyUsageException(parsed.EnsureNoUnknownOptions, "EnsureNoUnknownOptions()", context);

            var fresh = TryParse(args);
            if (fresh is not null)
            {
                ExpectOnlyUsageException(fresh.EnsureNoUnknownOptions, "EnsureNoUnknownOptions() without getters", context);
            }
        }
    }

    [Fact]
    public void Parse_CommandIsFirstArgument()
    {
        foreach (var (seed, iteration, args) in GeneratedCommandLines())
        {
            var cli = TryParse(args);
            if (cli is null)
            {
                continue;
            }

            var expected = args.Count == 0 ? "help" : args[0];
            Assert.True(
                cli.Command == expected,
                $"seed {seed} #{iteration}: Command was '{cli.Command}', expected '{expected}'. Arguments: {Show(args)}");
        }
    }

    [Fact]
    public void Parse_WithoutDashArgumentsEverythingIsPositional()
    {
        foreach (var seed in Seeds)
        {
            var rng = new Random(seed);
            for (var i = 0; i < CommandLinesPerSeed; i++)
            {
                var args = RandomList(rng, PlainTokens, 0, MaxArguments);
                var cli = CliArguments.Parse(args);

                Assert.True(
                    cli.Positionals.SequenceEqual(args.Skip(1)),
                    $"seed {seed} #{i}: Positionals {Show(cli.Positionals)} differ from {Show(args.Skip(1))}");
            }
        }
    }

    [Fact]
    public void Parse_EqualsAndSpaceFormsAreEquivalent()
    {
        foreach (var seed in Seeds)
        {
            var rng = new Random(seed);
            for (var i = 0; i < CommandLinesPerSeed; i++)
            {
                var name = OptionNames[rng.Next(OptionNames.Length)];
                var value = NonDashValues[rng.Next(NonDashValues.Length)];
                var before = RandomList(rng, PlainValues, 0, 3);
                var after = RandomList(rng, PlainValues, 0, 3);

                var equalsForm = new List<string> { "top" };
                equalsForm.AddRange(before);
                equalsForm.Add(name + "=" + value);
                equalsForm.AddRange(after);

                var spaceForm = new List<string> { "top" };
                spaceForm.AddRange(before);
                spaceForm.Add(name);
                spaceForm.Add(value);
                spaceForm.AddRange(after);

                var observed = Observe(equalsForm);
                Assert.DoesNotContain("usage:", observed, StringComparison.Ordinal);
                Assert.Equal(observed, Observe(spaceForm));
            }
        }
    }

    [Theory]
    [InlineData("-o", "--output")]
    [InlineData("-n", "--top")]
    [InlineData("-f", "--format")]
    public void Parse_AliasAndLongNameAreEquivalent(string alias, string longName)
    {
        foreach (var value in NonDashValues)
        {
            var viaAlias = new[] { "top", "a.log", alias, value, "x.json" };
            var viaLong = new[] { "top", "a.log", longName, value, "x.json" };
            var viaAliasEquals = new[] { "top", "a.log", alias + "=" + value, "x.json" };
            var viaLongEquals = new[] { "top", "a.log", longName + "=" + value, "x.json" };

            var expected = Observe(viaLong);
            Assert.DoesNotContain("usage:", expected, StringComparison.Ordinal);
            Assert.Equal(expected, Observe(viaAlias));
            Assert.Equal(expected, Observe(viaAliasEquals));
            Assert.Equal(expected, Observe(viaLongEquals));
        }
    }

    [Fact]
    public void Parse_NegativeNumbersArePositionals()
    {
        var cli = CliArguments.Parse(["top", "-5", "-1e3", "-.5"]);

        Assert.Equal(["-5", "-1e3", "-.5"], cli.Positionals);
    }

    // Surprising but accepted: IsNumber uses double.TryParse with the invariant culture, which accepts
    // "Infinity", "-Infinity", "NaN" and overflowing literals such as "1e400" (they become +/-Infinity).
    // So these tokens are classified as numbers: positionals when they stand alone, option values when
    // they follow an option. The parser does not reject non-finite numbers; this test pins that behaviour.
    [Fact]
    public void Parse_NonFiniteNumericTokensAreNumbersNotOptions()
    {
        var cli = CliArguments.Parse(["top", "-Infinity", "-1e400", "NaN"]);
        Assert.Equal(["-Infinity", "-1e400", "NaN"], cli.Positionals);

        var ratio = CliArguments.Parse(["diff", "a", "b", "--min-ratio", "-Infinity"]);
        Assert.Equal(double.NegativeInfinity, ratio.GetDouble("--min-ratio", 0));

        var overflow = CliArguments.Parse(["diff", "a", "b", "--min-ratio", "1e400"]);
        Assert.Equal(double.PositiveInfinity, overflow.GetDouble("--min-ratio", 0));

        var nan = CliArguments.Parse(["diff", "a", "b", "--min-ratio", "NaN"]);
        Assert.True(double.IsNaN(nan.GetDouble("--min-ratio", 0)));
    }

    // Surprising but accepted: a '-' value after an option is consumed as a value, and '=' with an empty
    // right-hand side yields an empty string rather than a missing-value error.
    [Fact]
    public void Parse_SingleDashAndEmptyEqualsValuesAreAccepted()
    {
        var single = CliArguments.Parse(["mine", "a.log", "-o", "-"]);
        Assert.Equal("-", single.GetString("--output"));

        var empty = CliArguments.Parse(["top", "a.log", "-x="]);
        Assert.Equal(string.Empty, empty.GetString("-x"));
    }

    // Surprising but accepted: '--=' and '-=' are split at the first '=' into option names "--" and "-".
    // They are not treated as positionals or as the '--' terminator; they are reported as unknown options.
    [Fact]
    public void Parse_DegenerateEqualsTokensAreUnknownOptions()
    {
        var cli = CliArguments.Parse(["top", "a.log", "--=", "-=5"]);

        var ex = Assert.Throws<UsageException>(cli.EnsureNoUnknownOptions);
        Assert.Contains("'top': --, -.", ex.Message, StringComparison.Ordinal);
    }

    // Surprising but accepted: any '=' suffix on a help flag is ignored, and the help flag never takes a value.
    [Fact]
    public void Parse_HelpFlagIgnoresEqualsValue()
    {
        var cli = CliArguments.Parse(["top", "a.log", "--help=nope"]);

        Assert.True(cli.WantsHelp);
        Assert.Equal(["a.log"], cli.Positionals);
    }

    [Theory]
    [MemberData(nameof(ValueOptions))]
    public void Parse_OptionAtEndWithoutValueThrowsUsage(string option)
    {
        var ex = Assert.Throws<UsageException>(() => CliArguments.Parse(["top", "a.log", option]));

        // The message names the canonical option, so an alias such as -o is reported as --output.
        var canonical = option switch
        {
            "-o" => "--output",
            "-n" => "--top",
            "-f" => "--format",
            _ => option,
        };
        Assert.Contains($"Option {canonical} requires a value.", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("5", 5)]
    [InlineData(" 7 ", 7)]
    [InlineData("-3", -3)]
    [InlineData("1.5", null)]
    [InlineData("1e3", null)]
    [InlineData("0x10", null)]
    [InlineData("٣", null)]
    [InlineData("99999999999", null)]
    [InlineData("", null)]
    public void GetInt_Cases(string raw, int? expected)
    {
        var cli = CliArguments.Parse(["top", "--top", raw]);

        if (expected is { } value)
        {
            Assert.Equal(value, cli.GetInt("--top", 0));
            return;
        }

        var ex = Assert.Throws<UsageException>(() => cli.GetInt("--top", 0));
        Assert.Contains("--top", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2.5", 2.5)]
    [InlineData("1e3", 1000.0)]
    [InlineData("2,5", null)]
    [InlineData("abc", null)]
    [InlineData("", null)]
    public void GetDouble_Cases(string raw, double? expected)
    {
        var original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var cli = CliArguments.Parse(["diff", "a", "b", "--min-ratio", raw]);

            if (expected is { } value)
            {
                Assert.Equal(value, cli.GetDouble("--min-ratio", 0));
                return;
            }

            var ex = Assert.Throws<UsageException>(() => cli.GetDouble("--min-ratio", 0));
            Assert.Contains("--min-ratio", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void EnsureNoUnknownOptions_ListsAllUnconsumedOptions()
    {
        var cli = CliArguments.Parse(["top", "a", "--bogus", "1", "--other", "2"]);

        var ex = Assert.Throws<UsageException>(cli.EnsureNoUnknownOptions);
        Assert.Contains("--bogus", ex.Message, StringComparison.Ordinal);
        Assert.Contains("--other", ex.Message, StringComparison.Ordinal);
    }

    private static IEnumerable<(int Seed, int Iteration, IReadOnlyList<string> Args)> GeneratedCommandLines()
    {
        foreach (var seed in Seeds)
        {
            var rng = new Random(seed);
            for (var i = 0; i < CommandLinesPerSeed; i++)
            {
                yield return (seed, i, RandomList(rng, Vocabulary, 0, MaxArguments));
            }
        }
    }

    private static List<string> RandomList(Random rng, string[] pool, int minCount, int maxCount)
    {
        var count = rng.Next(minCount, maxCount + 1);
        var list = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            list.Add(pool[rng.Next(pool.Length)]);
        }

        return list;
    }

    private static CliArguments? TryParse(IReadOnlyList<string> args)
    {
        try
        {
            return CliArguments.Parse(args);
        }
        catch (UsageException)
        {
            return null;
        }
    }

    /// <summary>Canonical observable state of a parse, or the usage message if parsing is rejected.</summary>
    private static string Observe(IReadOnlyList<string> args)
    {
        var cli = TryParse(args);
        if (cli is null)
        {
            return "usage: " + Show(args);
        }

        var parts = new List<string>
        {
            "command=" + cli.Command,
            "positionals=" + Show(cli.Positionals),
        };
        foreach (var name in CanonicalNames)
        {
            parts.Add(name + "=" + (cli.GetString(name) is { } v ? Show([v]) : "<none>"));
        }

        return string.Join("; ", parts);
    }

    private static void ExpectOnlyUsageException(Action action, string call, string context)
    {
        try
        {
            action();
        }
        catch (UsageException)
        {
        }
        catch (Exception ex)
        {
            Assert.Fail($"{context}: {call} threw {ex.GetType().FullName}: {ex.Message}");
        }
    }

    private static string Show(IEnumerable<string> args) =>
        "[" + string.Join(", ", args.Select(a => "\"" + a + "\"")) + "]";
}
