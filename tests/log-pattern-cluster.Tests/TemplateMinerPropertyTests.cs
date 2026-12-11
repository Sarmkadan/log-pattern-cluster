// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace LogPatternCluster.Tests;

/// <summary>Invariants every snapshot must satisfy for any seeded corpus and any option set.</summary>
public class TemplateMinerPropertyTests
{
    private const int LinesPerCorpus = 2000;

    private static readonly DrainOptions ThresholdOne = new() { SimilarityThreshold = 1 };

    private static readonly DrainOptions[] OptionSets =
    [
        new DrainOptions(),
        new DrainOptions { Depth = 3 },
        new DrainOptions { Depth = 6, SimilarityThreshold = 0.7 },
        new DrainOptions { MaxChildren = 2 },
        new DrainOptions { SimilarityThreshold = 0 },
        ThresholdOne,
        new DrainOptions { MaxSamples = 0 },
    ];

    private static readonly string[] Vocabulary =
    [
        "user", "login", "failed", "request", "timeout", "cache", "miss", "retry",
        "connected", "port", "session", "closed", "error", "warning", "ok",
    ];

    public static TheoryData<int, int> SeedAndOptionSet()
    {
        var data = new TheoryData<int, int>();
        for (var seed = 1; seed <= 15; seed++)
        {
            for (var set = 0; set < OptionSets.Length; set++)
            {
                data.Add(seed, set);
            }
        }

        return data;
    }

    public static TheoryData<int> ThresholdOneSeeds()
    {
        var data = new TheoryData<int>();
        for (var seed = 1; seed <= 15; seed++)
        {
            data.Add(seed);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SeedAndOptionSet))]
    public void Counts_SumToTotalLines(int seed, int optionSet)
    {
        var (lines, snapshot) = Mine(seed, optionSet);

        Assert.Equal(lines.Count(l => !string.IsNullOrWhiteSpace(l)), snapshot.TotalLines);
        Assert.Equal(snapshot.TotalLines, snapshot.Templates.Sum(t => t.Count));
    }

    [Theory]
    [MemberData(nameof(SeedAndOptionSet))]
    public void Patterns_AreUnique(int seed, int optionSet)
    {
        var (_, snapshot) = Mine(seed, optionSet);

        var patterns = snapshot.Templates.Select(t => t.Pattern).ToList();
        Assert.Equal(patterns.Count, patterns.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(SeedAndOptionSet))]
    public void Ids_AreUniqueAndDerivedFromPattern(int seed, int optionSet)
    {
        var (_, snapshot) = Mine(seed, optionSet);

        foreach (var template in snapshot.Templates)
        {
            Assert.Equal(Template.IdFor(template.Pattern), template.Id);
            Assert.Matches("^[0-9a-f]{12}$", template.Id);
        }

        var ids = snapshot.Templates.Select(t => t.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(SeedAndOptionSet))]
    public void Templates_AreOrderedByCountThenPattern(int seed, int optionSet)
    {
        var (_, snapshot) = Mine(seed, optionSet);

        var expected = snapshot.Templates
            .OrderByDescending(t => t.Count)
            .ThenBy(t => t.Pattern, StringComparer.Ordinal)
            .Select(t => t.Pattern)
            .ToList();
        Assert.Equal(expected, snapshot.Templates.Select(t => t.Pattern));
    }

    [Theory]
    [MemberData(nameof(SeedAndOptionSet))]
    public void Samples_RespectMaxSamplesAndMatchTheirTemplate(int seed, int optionSet)
    {
        var options = OptionSets[optionSet];
        var (lines, snapshot) = Mine(seed, optionSet);
        var inputs = lines.ToHashSet(StringComparer.Ordinal);
        var masker = new Masker();

        foreach (var template in snapshot.Templates)
        {
            Assert.True(template.Samples.Count <= options.MaxSamples,
                $"template '{template.Pattern}' has {template.Samples.Count} samples, limit {options.MaxSamples}");
            foreach (var sample in template.Samples)
            {
                Assert.Contains(sample, inputs);
                Assert.True(Matches(template.Pattern, masker.Mask(sample)),
                    $"sample does not match template '{template.Pattern}'");
            }
        }
    }

    [Theory]
    [MemberData(nameof(SeedAndOptionSet))]
    public void EveryInputLine_MatchesAtLeastOneTemplate(int seed, int optionSet)
    {
        var (lines, snapshot) = Mine(seed, optionSet);
        var masker = new Masker();
        var patterns = snapshot.Templates.Select(t => Tokens(t.Pattern)).ToList();

        foreach (var line in lines)
        {
            var masked = Tokens(masker.Mask(line));
            Assert.True(patterns.Any(p => MatchesTokens(p, masked)), $"no template matches '{string.Join(' ', masked)}'");
        }
    }

    [Theory]
    [MemberData(nameof(SeedAndOptionSet))]
    public void Mining_IsDeterministic(int seed, int optionSet)
    {
        var options = OptionSets[optionSet];
        var lines = Corpus(seed);

        var first = MineLines(lines, options);
        var second = MineLines(lines, options);

        Assert.Equal(Fingerprint(first), Fingerprint(second));
    }

    [Theory]
    [MemberData(nameof(SeedAndOptionSet))]
    public void Counts_AreAllPositive(int seed, int optionSet)
    {
        var (_, snapshot) = Mine(seed, optionSet);

        Assert.All(snapshot.Templates, t => Assert.True(t.Count > 0, $"template '{t.Pattern}' has count {t.Count}"));
    }

    [Theory]
    [MemberData(nameof(ThresholdOneSeeds))]
    public void ThresholdOne_NeverIntroducesWildcards(int seed)
    {
        var (lines, snapshot) = Mine(seed, Array.IndexOf(OptionSets, ThresholdOne));
        var masker = new Masker();
        var normalisedMasked = lines
            .Select(l => string.Join(' ', Tokens(masker.Mask(l))))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var template in snapshot.Templates)
        {
            Assert.DoesNotContain(Tokens(template.Pattern), token => token == DrainTree.Wildcard);
            Assert.Contains(template.Pattern, normalisedMasked);
        }
    }

    /// <summary>Corpora and snapshots are shared across properties so each (seed, option set) is mined once per run.</summary>
    private static readonly ConcurrentDictionary<int, List<string>> Corpora = new();
    private static readonly ConcurrentDictionary<(int Seed, int OptionSet), TemplateSnapshot> Snapshots = new();

    private static List<string> Corpus(int seed) => Corpora.GetOrAdd(seed, s => RandomCorpus(s, LinesPerCorpus));

    private static (List<string> Lines, TemplateSnapshot Snapshot) Mine(int seed, int optionSet)
    {
        var lines = Corpus(seed);
        var snapshot = Snapshots.GetOrAdd((seed, optionSet),
            _ => MineLines(lines, OptionSets[optionSet]).Snapshot($"seed-{seed}"));
        return (lines, snapshot);
    }

    private static TemplateMiner MineLines(IEnumerable<string> lines, DrainOptions options)
    {
        var miner = new TemplateMiner(options);
        foreach (var line in lines)
        {
            miner.Add(line);
        }

        return miner;
    }

    private static List<(string Pattern, long Count, string Samples)> Fingerprint(TemplateMiner miner) =>
        miner.Snapshot("fingerprint").Templates
            .Select(t => (t.Pattern, t.Count, string.Join('\n', t.Samples)))
            .ToList();

    /// <summary>
    /// True when <paramref name="masked"/> is an instance of <paramref name="pattern"/>: same token count, and every
    /// pattern token is either the wildcard or equal to the corresponding masked token.
    /// </summary>
    private static bool Matches(string pattern, string masked) => MatchesTokens(Tokens(pattern), Tokens(masked));

    private static bool MatchesTokens(string[] expected, string[] actual)
    {
        if (expected.Length != actual.Length)
        {
            return false;
        }

        for (var i = 0; i < expected.Length; i++)
        {
            if (expected[i] != DrainTree.Wildcard && !string.Equals(expected[i], actual[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string[] Tokens(string text) =>
        text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Random lines of 1..10 tokens, mixed with a share of <see cref="SyntheticCorpus"/> lines, shuffled with the same seed.
    /// Returns exactly <paramref name="lines"/> lines. Note that <see cref="SyntheticCorpus.Requests"/> embeds a fresh GUID
    /// on every call, so a corpus must be generated once and reused when comparing two mining runs.
    /// </summary>
    private static List<string> RandomCorpus(int seed, int lines)
    {
        var rng = new Random(seed);
        var share = lines / 20;
        var synthetic = SyntheticCorpus.Login(share, seed)
            .Concat(SyntheticCorpus.Requests(share, seed))
            .Concat(SyntheticCorpus.CacheMiss(share, seed))
            .Concat(SyntheticCorpus.Errors(share, seed))
            .ToList();

        var corpus = new List<string>(lines);
        for (var i = 0; i < lines - synthetic.Count; i++)
        {
            corpus.Add(RandomLine(rng));
        }

        corpus.AddRange(synthetic);
        return SyntheticCorpus.Shuffle(corpus, seed);
    }

    private static string RandomLine(Random rng)
    {
        var count = rng.Next(1, 11);
        var builder = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                builder.Append(Separator(rng));
            }

            builder.Append(RandomToken(rng));
        }

        return builder.ToString();
    }

    private static string Separator(Random rng)
    {
        var roll = rng.Next(100);
        return roll < 5 ? "  " : roll < 15 ? "\t" : " ";
    }

    private static string RandomToken(Random rng) => rng.Next(9) switch
    {
        0 or 1 or 2 => Vocabulary[rng.Next(Vocabulary.Length)],
        3 => rng.Next(100000).ToString(CultureInfo.InvariantCulture),
        4 => string.Create(CultureInfo.InvariantCulture, $"{rng.Next(1000)}.{rng.Next(100):D2}"),
        5 => $"id{rng.Next(50)}",
        6 => $"{rng.Next(256)}.{rng.Next(256)}.{rng.Next(256)}.{rng.Next(256)}",
        7 => "0x" + rng.Next().ToString("x", CultureInfo.InvariantCulture),
        _ => string.Create(CultureInfo.InvariantCulture,
            $"2026-12-{rng.Next(1, 29):D2}T{rng.Next(24):D2}:{rng.Next(60):D2}:{rng.Next(60):D2}Z"),
    };
}
