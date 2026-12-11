// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

namespace LogPatternCluster;

/// <summary>Implements the CLI sub-commands. Output goes to the supplied writers so commands are testable.</summary>
public sealed class Commands(TextWriter stdout, TextWriter stderr)
{
    /// <summary>Usage text.</summary>
    public const string Usage = """
        logclust - group log lines into templates (Drain) and diff them between runs

        Usage:
          logclust mine <log|-> -o <out.json|store.db[#run]> [input options]
          logclust top  <log|-> [-n 20] [input options]
          logclust diff <before> <after> [--min-ratio 3] [--min-count 1]

        Input options:
          -f, --format <plain|json|journal>  input format (default plain)
          --field <name>                    JSON message field, dotted paths allowed (default message)
          --depth <n>                       Drain tree depth (default 4)
          --sim <0..1>                      similarity threshold (default 0.4)
          --max-children <n>                max children per tree node (default 100)
          --samples <n>                     raw samples kept per template (default 3)
          --delimiters <chars>              extra token separators besides whitespace, e.g. "=,;" (default none)

        Snapshots ending in .db/.sqlite are SQLite stores; append #name to pick a run
        (mine defaults the run name to the input file name, diff defaults to the latest run).

        Use -- to end options (for file names starting with '-').
        """;

    /// <summary>Runs the CLI and returns the process exit code.</summary>
    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken = default)
    {
        try
        {
            var cli = CliArguments.Parse(args);
            if (cli.Command is "help" or "--help" or "-h" || cli.WantsHelp)
            {
                await stdout.WriteLineAsync(Usage).ConfigureAwait(false);
                return 0;
            }

            return cli.Command switch
            {
                "mine" => await MineAsync(cli, cancellationToken).ConfigureAwait(false),
                "top" => await TopAsync(cli, cancellationToken).ConfigureAwait(false),
                "diff" => Diff(cli),
                _ => throw new UsageException($"Unknown command '{cli.Command}'. Run 'logclust help'."),
            };
        }
        catch (UsageException ex)
        {
            await stderr.WriteLineAsync(ex.Message).ConfigureAwait(false);
            return 2;
        }
        catch (OperationCanceledException)
        {
            await stderr.WriteLineAsync("cancelled").ConfigureAwait(false);
            return 130;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or KeyNotFoundException
            or InvalidDataException or System.Text.Json.JsonException or ArgumentException
            or Microsoft.Data.Sqlite.SqliteException or FormatException)
        {
            await stderr.WriteLineAsync("error: " + ex.Message).ConfigureAwait(false);
            return 1;
        }
    }

    private async Task<int> MineAsync(CliArguments cli, CancellationToken cancellationToken)
    {
        var input = cli.Require(0, "input log file");
        var output = cli.GetString("--output") ?? throw new UsageException("mine requires -o <file>.");
        var (outPath, _) = SnapshotFile.Split(output);
        var fullOut = Path.GetFullPath(outPath);
        if (input != "-")
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(Path.GetFullPath(input), fullOut, comparison))
            {
                throw new UsageException("Output must not be the input file.");
            }
        }

        var dir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            throw new UsageException($"Output directory '{dir}' does not exist.");
        }

        if (Directory.Exists(fullOut))
        {
            throw new UsageException($"Output '{outPath}' is a directory.");
        }

        var snapshot = await MineInputAsync(cli, input, cancellationToken).ConfigureAwait(false);
        cli.EnsureNoUnknownOptions();
        var runName = input == "-" ? "stdin" : Path.GetFileName(input);
        SnapshotFile.Write(output, snapshot, runName);
        await stdout.WriteLineAsync($"{snapshot.TotalLines} lines -> {snapshot.Templates.Count} templates written to {output}").ConfigureAwait(false);
        return 0;
    }

    private async Task<int> TopAsync(CliArguments cli, CancellationToken cancellationToken)
    {
        var input = cli.Require(0, "input log file");
        var top = cli.GetInt("--top", 20);
        if (top < 1)
        {
            throw new UsageException("-n must be positive.");
        }

        var snapshot = await MineInputAsync(cli, input, cancellationToken).ConfigureAwait(false);
        cli.EnsureNoUnknownOptions();
        ReportWriter.WriteTop(stdout, snapshot, top);
        return 0;
    }

    private int Diff(CliArguments cli)
    {
        var beforePath = cli.Require(0, "before snapshot");
        var afterPath = cli.Require(1, "after snapshot");
        var minRatio = cli.GetDouble("--min-ratio", 3);
        var minCount = cli.GetInt("--min-count", 1);
        cli.EnsureNoUnknownOptions();
        if (!(minRatio > 1))
        {
            throw new UsageException("--min-ratio must be greater than 1.");
        }

        var before = SnapshotFile.Read(beforePath);
        var after = SnapshotFile.Read(afterPath);
        var report = TemplateDiff.Compute(before, after, minRatio, minCount);
        ReportWriter.WriteDiff(stdout, report, before, after);
        return 0;
    }

    private async Task<TemplateSnapshot> MineInputAsync(CliArguments cli, string input, CancellationToken cancellationToken)
    {
        if (input != "-" && !File.Exists(input))
        {
            throw new UsageException($"Input '{input}' does not exist.");
        }

        var formatName = cli.GetString("--format", "plain")!;
        var field = cli.GetString("--field", "message")!;
        var options = new DrainOptions
        {
            Depth = cli.GetInt("--depth", 4),
            SimilarityThreshold = cli.GetDouble("--sim", 0.4),
            MaxChildren = cli.GetInt("--max-children", 100),
            MaxSamples = cli.GetInt("--samples", 3),
            ExtraDelimiters = cli.GetString("--delimiters", "")!,
        };

        LogFormat format;
        try
        {
            format = LogFormatParser.Parse(formatName);
        }
        catch (ArgumentException)
        {
            throw new UsageException($"Unknown log format '{formatName}'. Use plain, json or journal.");
        }

        try
        {
            options.Validate();
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new UsageException(ex.ParamName switch
            {
                nameof(DrainOptions.Depth) => "--depth must be at least 3.",
                nameof(DrainOptions.SimilarityThreshold) => "--sim must be within 0..1.",
                nameof(DrainOptions.MaxChildren) => "--max-children must be positive.",
                nameof(DrainOptions.MaxSamples) => "--samples must not be negative.",
                _ => ex.Message,
            });
        }

        cli.EnsureNoUnknownOptions();
        var reader = new LogReader(format, field);
        var miner = new TemplateMiner(options);
        await miner.MineAsync(reader.ReadFileAsync(input, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (reader.MalformedRecords > 0)
        {
            await stderr.WriteLineAsync($"warning: {reader.MalformedRecords} of {miner.TotalLines} JSON records were not valid JSON or had no '{field}' field; the raw line was used.").ConfigureAwait(false);
        }

        return miner.Snapshot(input == "-" ? "stdin" : Path.GetFullPath(input));
    }
}
