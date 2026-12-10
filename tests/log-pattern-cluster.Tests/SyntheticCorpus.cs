// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Globalization;

namespace LogPatternCluster.Tests;

/// <summary>Deterministic synthetic log corpora with known templates.</summary>
internal static class SyntheticCorpus
{
    public static IEnumerable<string> Login(int count, int seed = 1)
    {
        var rng = new Random(seed);
        for (var i = 0; i < count; i++)
        {
            yield return string.Create(CultureInfo.InvariantCulture,
                $"2026-12-01T10:{i % 60:D2}:{rng.Next(60):D2}Z INFO user {rng.Next(100000)} logged in from 10.{rng.Next(256)}.{rng.Next(256)}.{rng.Next(256)}");
        }
    }

    public static IEnumerable<string> Requests(int count, int seed = 2)
    {
        var rng = new Random(seed);
        for (var i = 0; i < count; i++)
        {
            yield return string.Create(CultureInfo.InvariantCulture,
                $"request {Guid.NewGuid()} completed in {rng.Next(1, 900)} ms status {200 + rng.Next(3)}");
        }
    }

    public static IEnumerable<string> CacheMiss(int count, int seed = 3)
    {
        string[] keys = ["users", "orders", "carts", "sessions", "prices"];
        var rng = new Random(seed);
        for (var i = 0; i < count; i++)
        {
            yield return $"cache miss for key {keys[rng.Next(keys.Length)]} on shard 0x{rng.Next():x}";
        }
    }

    public static IEnumerable<string> Errors(int count, int seed = 4)
    {
        var rng = new Random(seed);
        for (var i = 0; i < count; i++)
        {
            yield return string.Create(CultureInfo.InvariantCulture,
                $"ERROR payment gateway timeout after {rng.Next(1, 30)} retries");
        }
    }

    public static List<string> Shuffle(IEnumerable<string> lines, int seed = 7)
    {
        var list = lines.ToList();
        var rng = new Random(seed);
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }

    public static TemplateSnapshot Mine(IEnumerable<string> lines, string source = "test")
    {
        var miner = new TemplateMiner();
        foreach (var line in lines)
        {
            miner.Add(line);
        }

        return miner.Snapshot(source);
    }
}
