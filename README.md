# log-pattern-cluster

`logclust` groups millions of raw log lines into templates with the [Drain](https://jiemingzhu.github.io/pub/pjhe_icws2017.pdf) algorithm and diffs template frequencies between two runs or deploys.

## Why

After a release the question on call is rarely "what do the logs say" - it is "what is *new* in the logs". Grepping does not answer that: request ids, timestamps and IPs make every line unique. `logclust` masks the variable parts, clusters what remains into templates such as

```
<TS> INFO user <NUM> logged in from <IP>
cache miss for key <*> on shard <HEX>
```

and compares the template mix of two snapshots, normalised by total volume, so you see which messages appeared, disappeared or started spiking.

## Features (v0.1)

- Input: plain text, JSON lines (configurable message field, dotted paths like `log.msg`; a literal dotted key such as `error.message` is preferred over the nested path when present), `journalctl -o export` (including binary fields). For JSON lines and journal messages only the first non-blank line of a multi-line message (such as the head of a stack trace) is clustered and sampled.
- Streaming via `System.IO.Pipelines`; memory is bounded by the number of templates, not the file size. Overlong lines are truncated.
- Masking of timestamps, GUIDs, IPv4/IPv6, hex values and numbers before clustering.
- Fixed-depth Drain parse tree with configurable depth, similarity threshold and fan-out.
- Stable template ids (hash of the pattern), so the same template keeps its id across runs.
- Snapshots as JSON files or as named runs in a SQLite file for repeated comparisons.

## Install

Requires the .NET 10 SDK.

```bash
git clone <this repository> && cd log-pattern-cluster
dotnet pack src/log-pattern-cluster -o ./nupkg
dotnet tool install --tool-path ./tools --add-source ./nupkg LogPatternCluster
./tools/logclust help
```

Or run directly: `dotnet run --project src/log-pattern-cluster -- <args>`.

## Quick start

```bash
# Most frequent templates
logclust top app.log -n 20

# Snapshot before and after a deploy, then diff
logclust mine before.log -o before.json
logclust mine after.log  -o after.json
logclust diff before.json after.json --min-ratio 3

# Keep runs in SQLite (run name defaults to the input file name)
logclust mine release-41.log -o runs.db
logclust mine release-42.log -o runs.db#r42
logclust diff runs.db#release-41.log runs.db      # latest run on the right

# JSON lines and journald
logclust top service.jsonl -f json --field msg
journalctl -u api -o export --since -1h | logclust mine - -f journal -o now.json
```

`diff` prints three sections:

- **NEW** - templates only in the second snapshot;
- **SPIKING** - templates whose share of all lines grew at least `--min-ratio` times;
- **VANISHED** - templates only in the first snapshot.

Use `--min-count` to ignore rare templates. Tuning: `--depth` (default 4), `--sim` (0.4), `--max-children` (100), `--samples` (3).

Exit codes: `0` success, `1` I/O or data error, `2` usage error, `130` cancelled.

## Build and test

```bash
dotnet build
dotnet test
```

Tests use synthetic corpora with known templates and in-memory SQLite; they run offline.

## Roadmap

- v0.2: `--fail-on-new` exit code for CI gates, JSON output of diff reports, `runs` subcommand to list and prune stored runs, custom masking rules from a config file, gzip input, dropping (falling) templates, template matching across slightly changed patterns.
- Later: parallel mining with tree merge, logfmt input, Drain3-style parameter extraction.
- Out of scope: live tailing, UI, distributed ingestion, ML beyond Drain.

## License

MIT - see [LICENSE](LICENSE).
