// Copyright (c) 2026 Vladyslav Zaiets. Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace LogPatternCluster;

/// <summary>
/// Reads and writes snapshots by location. <c>*.json</c> paths are JSON files; <c>*.db</c>, <c>*.sqlite</c> and
/// <c>*.sqlite3</c> paths are <see cref="TemplateStore"/> databases, optionally suffixed with <c>#run-name</c>.
/// </summary>
public static class SnapshotFile
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>True when the location refers to a SQLite store.</summary>
    public static bool IsDatabase(string location)
    {
        var (path, _) = Split(location);
        return HasDatabaseExtension(path);
    }

    /// <summary>Writes a snapshot. For databases, <paramref name="defaultRunName"/> is used when no <c>#run</c> suffix is given.</summary>
    public static void Write(string location, TemplateSnapshot snapshot, string defaultRunName)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var (path, run) = Split(location);
        if (IsDatabase(location))
        {
            using var store = new TemplateStore(path);
            store.Save(run ?? defaultRunName, snapshot);
            return;
        }

        var full = Path.GetFullPath(path);
        var tmp = full + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, snapshot, Json);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tmp, full, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(tmp);
            }
            catch (IOException)
            {
                // Best effort: the original failure is what the caller needs to see.
            }
            catch (UnauthorizedAccessException)
            {
                // Best effort: the original failure is what the caller needs to see.
            }

            throw;
        }
    }

    /// <summary>Reads a snapshot; for databases without a <c>#run</c> suffix the latest run is loaded.</summary>
    public static TemplateSnapshot Read(string location)
    {
        var (path, run) = Split(location);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Snapshot '{path}' does not exist.", path);
        }

        if (IsDatabase(location))
        {
            using var store = new TemplateStore(path);
            return store.Load(run);
        }

        using var stream = File.OpenRead(path);
        var snapshot = JsonSerializer.Deserialize<TemplateSnapshot>(stream, Json)
            ?? throw new InvalidDataException($"Snapshot '{path}' is empty.");
        return Normalise(snapshot, path);
    }

    private static TemplateSnapshot Normalise(TemplateSnapshot snapshot, string path)
    {
        if (snapshot.Templates is null)
        {
            throw new InvalidDataException($"Snapshot '{path}' has no 'templates' array; is it a logclust snapshot?");
        }

        var templates = new List<Template>(snapshot.Templates.Count);
        for (var index = 0; index < snapshot.Templates.Count; index++)
        {
            var template = snapshot.Templates[index];
            if (template is null || string.IsNullOrEmpty(template.Pattern))
            {
                throw new InvalidDataException($"Snapshot '{path}': template #{index} has no pattern.");
            }

            if (template.Count < 0)
            {
                throw new InvalidDataException($"Snapshot '{path}': template #{index} has a negative 'count' ({template.Count}).");
            }

            var samples = template.Samples is null
                ? new List<string>()
                : template.Samples.Where(sample => sample is not null).ToList();
            templates.Add(template with
            {
                Id = string.IsNullOrEmpty(template.Id) ? Template.IdFor(template.Pattern) : template.Id,
                Samples = samples,
            });
        }

        if (snapshot.TotalLines < 0)
        {
            throw new InvalidDataException($"Snapshot '{path}' has a negative 'totalLines' ({snapshot.TotalLines}).");
        }

        return snapshot with { Source = snapshot.Source ?? path, Templates = templates };
    }

    internal static (string Path, string? Run) Split(string location)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(location);
        for (var hash = location.IndexOf('#'); hash >= 0; hash = location.IndexOf('#', hash + 1))
        {
            if (!HasDatabaseExtension(location[..hash]))
            {
                continue;
            }

            if (hash == location.Length - 1)
            {
                throw new ArgumentException($"Run name after '#' is empty in '{location}'.", nameof(location));
            }

            return (location[..hash], location[(hash + 1)..]);
        }

        return (location, null);
    }

    private static bool HasDatabaseExtension(string path)
    {
        var ext = Path.GetExtension(path).ToUpperInvariant();
        return ext is ".DB" or ".SQLITE" or ".SQLITE3";
    }
}
