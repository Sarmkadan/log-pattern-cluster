// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Globalization;

namespace LogPatternCluster;

/// <summary>
/// Fixed-depth parse tree from the Drain algorithm (He et al., ICWS 2017). Lines are routed by token
/// count and then by their leading tokens; at the leaf the most similar cluster absorbs the line if the
/// similarity reaches the threshold, otherwise a new cluster is created.
/// </summary>
public sealed class DrainTree
{
    /// <summary>Wildcard token used for variable positions.</summary>
    public const string Wildcard = "<*>";

    private readonly DrainOptions _options;
    private readonly Node _root = new();
    private readonly List<Cluster> _clusters = [];

    /// <summary>Creates an empty tree.</summary>
    public DrainTree(DrainOptions? options = null)
    {
        _options = options ?? new DrainOptions();
        _options.Validate();
    }

    /// <summary>Number of clusters discovered so far.</summary>
    public int ClusterCount => _clusters.Count;

    /// <summary>Total lines added.</summary>
    public long TotalLines { get; private set; }

    /// <summary>
    /// Adds a pre-masked message; <paramref name="raw"/> is kept as a sample. Returns the current pattern of the matched cluster.
    /// </summary>
    /// <remarks>
    /// An empty or whitespace-only <paramref name="masked"/> is not rejected. It has zero tokens, so it joins or
    /// creates the zero-token cluster, whose pattern is the empty string. <c>TemplateMiner</c> drops blank raw
    /// messages, but a masking rule that blanks a non-empty line still reaches this method.
    /// </remarks>
    public string Add(string masked, string? raw = null)
    {
        ArgumentNullException.ThrowIfNull(masked);
        var tokens = Tokenize(masked);
        TotalLines++;
        var leaf = Descend(tokens);
        var cluster = FindBest(leaf.Clusters, tokens);
        if (cluster is null)
        {
            cluster = new Cluster(tokens);
            leaf.Clusters.Add(cluster);
            _clusters.Add(cluster);
        }
        else
        {
            cluster.Merge(tokens);
        }

        cluster.Count++;
        if (cluster.Samples.Count < _options.MaxSamples)
        {
            cluster.Samples.Add(raw ?? masked);
        }

        return cluster.Pattern;
    }

    /// <summary>Returns the templates ordered by descending count. Clusters that converged to the same pattern are merged.</summary>
    public IReadOnlyList<Template> GetTemplates()
    {
        return _clusters
            .GroupBy(c => c.Pattern, StringComparer.Ordinal)
            .Select(g => new Template(
                Template.IdFor(g.Key),
                g.Key,
                g.Sum(c => c.Count),
                g.SelectMany(c => c.Samples).Take(_options.MaxSamples).ToList()))
            .OrderByDescending(t => t.Count)
            .ThenBy(t => t.Pattern, StringComparer.Ordinal)
            .ToList();
    }

    private string[] Tokenize(string text)
    {
        var tokens = new List<string>();
        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c) || _options.ExtraDelimiters.Contains(c))
            {
                if (start >= 0)
                {
                    tokens.Add(text[start..i]);
                    start = -1;
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }

        if (start >= 0)
        {
            tokens.Add(text[start..]);
        }

        return tokens.ToArray();
    }

    private Node Descend(string[] tokens)
    {
        var node = _root.Child(tokens.Length.ToString(CultureInfo.InvariantCulture), int.MaxValue);
        var levels = Math.Min(_options.Depth - 2, tokens.Length);
        for (var i = 0; i < levels; i++)
        {
            var key = HasDigit(tokens[i]) ? Wildcard : tokens[i];
            node = node.Child(key, _options.MaxChildren);
        }

        return node;
    }

    private Cluster? FindBest(List<Cluster> candidates, string[] tokens)
    {
        Cluster? best = null;
        var bestSim = -1.0;
        var bestParams = -1;
        foreach (var candidate in candidates)
        {
            var (sim, parameters) = Similarity(candidate.Tokens, tokens);
            if (sim > bestSim || (sim == bestSim && parameters > bestParams))
            {
                best = candidate;
                bestSim = sim;
                bestParams = parameters;
            }
        }

        return best is not null && bestSim >= _options.SimilarityThreshold ? best : null;
    }

    internal static (double Similarity, int Parameters) Similarity(string[] template, string[] tokens)
    {
        if (template.Length != tokens.Length)
        {
            return (0, 0);
        }

        if (template.Length == 0)
        {
            return (1, 0);
        }

        var same = 0;
        var parameters = 0;
        for (var i = 0; i < template.Length; i++)
        {
            if (template[i] == Wildcard)
            {
                parameters++;
            }
            else if (string.Equals(template[i], tokens[i], StringComparison.Ordinal))
            {
                same++;
            }
        }

        return ((double)same / template.Length, parameters);
    }

    private static bool HasDigit(string token)
    {
        foreach (var c in token)
        {
            if (char.IsAsciiDigit(c))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class Node
    {
        private readonly Dictionary<string, Node> _children = new(StringComparer.Ordinal);

        public List<Cluster> Clusters { get; } = [];

        public Node Child(string key, int maxChildren)
        {
            if (_children.TryGetValue(key, out var child))
            {
                return child;
            }

            if (key != Wildcard && _children.Count >= maxChildren - (_children.ContainsKey(Wildcard) ? 0 : 1))
            {
                key = Wildcard;
                if (_children.TryGetValue(key, out child))
                {
                    return child;
                }
            }

            child = new Node();
            _children[key] = child;
            return child;
        }
    }

    private sealed class Cluster(string[] tokens)
    {
        private string? _pattern;

        public string[] Tokens { get; } = tokens;

        public long Count { get; set; }

        public List<string> Samples { get; } = [];

        public string Pattern => _pattern ??= string.Join(' ', Tokens);

        public void Merge(string[] tokens)
        {
            for (var i = 0; i < Tokens.Length; i++)
            {
                if (Tokens[i] != Wildcard && !string.Equals(Tokens[i], tokens[i], StringComparison.Ordinal))
                {
                    Tokens[i] = Wildcard;
                    _pattern = null;
                }
            }
        }
    }
}
