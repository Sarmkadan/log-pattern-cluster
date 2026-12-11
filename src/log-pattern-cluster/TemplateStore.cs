// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LogPatternCluster;

/// <summary>Persists snapshots ("runs") in a SQLite database so several deploys can be compared repeatedly.</summary>
public sealed class TemplateStore : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly bool _ownsConnection;

    /// <summary>Opens (and creates if needed) the database at <paramref name="path"/>.</summary>
    public TemplateStore(string path)
        : this(new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()), ownsConnection: true)
    {
    }

    /// <summary>Uses an existing connection (for example an in-memory database). The connection is opened if needed.</summary>
    public TemplateStore(SqliteConnection connection, bool ownsConnection = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
        _ownsConnection = ownsConnection;
        try
        {
            if (_connection.State != System.Data.ConnectionState.Open)
            {
                _connection.Open();
            }

            Execute("""
                PRAGMA foreign_keys = ON;
                CREATE TABLE IF NOT EXISTS runs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL UNIQUE,
                    source TEXT NOT NULL,
                    created_utc TEXT NOT NULL,
                    total_lines INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS templates (
                    run_id INTEGER NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
                    template_id TEXT NOT NULL,
                    pattern TEXT NOT NULL,
                    count INTEGER NOT NULL,
                    samples TEXT NOT NULL,
                    PRIMARY KEY (run_id, template_id)
                );
                """);
        }
        catch
        {
            if (ownsConnection)
            {
                connection.Dispose();
            }

            throw;
        }
    }

    /// <summary>Saves a snapshot under <paramref name="runName"/>, replacing an existing run with the same name.</summary>
    public void Save(string runName, TemplateSnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runName);
        ArgumentNullException.ThrowIfNull(snapshot);
        using var tx = _connection.BeginTransaction();
        using (var delete = Command("DELETE FROM runs WHERE name = $name;", tx))
        {
            delete.Parameters.AddWithValue("$name", runName);
            delete.ExecuteNonQuery();
        }

        long runId;
        using (var insert = Command("INSERT INTO runs (name, source, created_utc, total_lines) VALUES ($name, $source, $created, $total) RETURNING id;", tx))
        {
            insert.Parameters.AddWithValue("$name", runName);
            insert.Parameters.AddWithValue("$source", snapshot.Source);
            insert.Parameters.AddWithValue("$created", snapshot.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$total", snapshot.TotalLines);
            runId = (long)insert.ExecuteScalar()!;
        }

        using (var row = Command("INSERT OR REPLACE INTO templates (run_id, template_id, pattern, count, samples) VALUES ($run, $id, $pattern, $count, $samples);", tx))
        {
            var pRun = row.Parameters.Add("$run", SqliteType.Integer);
            var pId = row.Parameters.Add("$id", SqliteType.Text);
            var pPattern = row.Parameters.Add("$pattern", SqliteType.Text);
            var pCount = row.Parameters.Add("$count", SqliteType.Integer);
            var pSamples = row.Parameters.Add("$samples", SqliteType.Text);
            foreach (var t in snapshot.Templates)
            {
                pRun.Value = runId;
                pId.Value = t.Id;
                pPattern.Value = t.Pattern;
                pCount.Value = t.Count;
                pSamples.Value = JsonSerializer.Serialize(t.Samples);
                row.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    /// <summary>Lists run names, oldest first.</summary>
    public IReadOnlyList<string> ListRuns()
    {
        using var cmd = Command("SELECT name FROM runs ORDER BY id;");
        using var reader = cmd.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    /// <summary>Loads a run by name, or the most recently saved run when <paramref name="runName"/> is null.</summary>
    /// <exception cref="KeyNotFoundException">No such run.</exception>
    public TemplateSnapshot Load(string? runName = null)
    {
        long runId;
        string source;
        DateTimeOffset created;
        long total;
        using (var cmd = Command(runName is null
            ? "SELECT id, source, created_utc, total_lines FROM runs ORDER BY id DESC LIMIT 1;"
            : "SELECT id, source, created_utc, total_lines FROM runs WHERE name = $name;"))
        {
            if (runName is not null)
            {
                cmd.Parameters.AddWithValue("$name", runName);
            }

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
            {
                throw new KeyNotFoundException(runName is null ? "The store contains no runs." : $"Run '{runName}' not found.");
            }

            runId = reader.GetInt64(0);
            source = reader.GetString(1);
            created = DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture);
            total = reader.GetInt64(3);
        }

        var templates = new List<Template>();
        using (var cmd = Command("SELECT template_id, pattern, count, samples FROM templates WHERE run_id = $run ORDER BY count DESC, pattern;"))
        {
            cmd.Parameters.AddWithValue("$run", runId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var samples = JsonSerializer.Deserialize<List<string>>(reader.GetString(3)) ?? [];
                templates.Add(new Template(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), samples));
            }
        }

        return new TemplateSnapshot(source, created, total, templates);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsConnection)
        {
            _connection.Dispose();
        }
    }

    private SqliteCommand Command(string sql, SqliteTransaction? tx = null)
    {
        var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        return cmd;
    }

    private void Execute(string sql)
    {
        using var cmd = Command(sql);
        cmd.ExecuteNonQuery();
    }
}
