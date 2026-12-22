using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Runtime;
using Microsoft.Data.Sqlite;

namespace Trex.Core.Memory;

/// <summary>Local transactional storage. Each operation owns its connection; SQLite serializes writers across processes.</summary>
public sealed partial class MemoryStore(string databasePath)
{
    public const int SchemaVersion = 4;
    public string DatabasePath { get; } = Path.GetFullPath(databasePath);

    internal SqliteConnection Open(bool maintenance = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        var lease = maintenance ? null : MaintenanceLease(false);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath, Pooling = false, DefaultTimeout = 20, // Writers queue here: on a slow disk a short wait gave up and lost the record.
        }.ToString());
        try
        {
            connection.Open();
            // The database holds imported history: owner-only on Unix (0600), with its journal files.
            Platform.SecureFile.RestrictExistingFiles(DatabasePath, DatabasePath + "-wal", DatabasePath + "-shm");
            connection.Disposed += (_, _) => lease?.Dispose();
            var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version"));
            if (version > SchemaVersion) throw new InvalidOperationException("Memory database requires a newer T-Rex. It was not changed.");
            Execute(connection, "PRAGMA foreign_keys=ON;");
            if (version < SchemaVersion)
            {
                if (version is 1 or 2)
                {
                    ValidateBackup(connection);
                    var safety = DatabasePath + ".before-schema-3-" + Guid.NewGuid().ToString("N") + ".db";
                    using var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = safety, Pooling = false }.ToString());
                    backup.Open();
                    connection.BackupDatabase(backup);
                }
                Execute(connection, "PRAGMA journal_mode=WAL;");
                using var transaction = connection.BeginTransaction();
                // Another process may have initialized the database while this connection waited.
                version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version", transaction));
                if (version == 0)
                {
                    Execute(connection, Schema, transaction);
                    version = 1;
                }
                if (version == 1)
                {
                    Execute(connection, SchemaTwo, transaction);
                    RebuildProseIndex(connection, transaction);
                    Execute(connection, "PRAGMA user_version=2", transaction);
                    version = 2;
                }
                if (version == 2)
                {
                    Execute(connection, "CREATE TABLE memory_sources(id TEXT PRIMARY KEY,project TEXT NOT NULL,body TEXT NOT NULL); CREATE INDEX memory_sources_project ON memory_sources(project); CREATE TABLE memory_snapshots(id TEXT NOT NULL,project TEXT NOT NULL,body TEXT NOT NULL,PRIMARY KEY(id,project)); PRAGMA user_version=3;", transaction);
                    version = 3;
                }
                if (version == 3)
                {
                    // Indexed link from each activity to the files it changed, so a file history never scans activity JSON.
                    Execute(connection, ActivityFilesSchema + """
                        INSERT OR IGNORE INTO activity_files(activity,project,path)
                          SELECT activity.id, activity.project, lower(ltrim(replace(trim(json_each.value),char(92),'/'),'./'))
                          FROM activity, json_each(activity.body,'$.files_changed') WHERE json_valid(activity.body);
                        PRAGMA user_version=4;
                        """, transaction);
                    version = 4;
                }
                if (version != SchemaVersion) throw new InvalidOperationException("Memory schema changed during initialization.");
                transaction.Commit();
            }
            return connection;
        }
        catch { connection.Dispose(); lease?.Dispose(); throw; }
    }

    private const string Schema = """
        CREATE TABLE projects(id TEXT PRIMARY KEY, path TEXT NOT NULL UNIQUE, name TEXT NOT NULL);
        CREATE TABLE records(id TEXT PRIMARY KEY, project TEXT NOT NULL, scope INTEGER NOT NULL,
          kind INTEGER NOT NULL, status INTEGER NOT NULL, expires TEXT, updated TEXT NOT NULL, source TEXT NOT NULL,
          body TEXT NOT NULL);
        CREATE INDEX records_scope ON records(project,scope,status,updated);
        CREATE INDEX records_source ON records(project,source);
        CREATE VIRTUAL TABLE memory_fts USING fts5(id UNINDEXED, content, tokenize='unicode61');
        CREATE TABLE edges(project TEXT NOT NULL, a TEXT NOT NULL REFERENCES records(id) ON DELETE CASCADE,
          b TEXT NOT NULL REFERENCES records(id) ON DELETE CASCADE, relation TEXT NOT NULL, PRIMARY KEY(a,b,relation));
        CREATE TABLE activity(id TEXT PRIMARY KEY, project TEXT NOT NULL, at TEXT NOT NULL, body TEXT NOT NULL);
        CREATE INDEX activity_scope ON activity(project,at);
        CREATE VIRTUAL TABLE activity_fts USING fts5(id UNINDEXED, content, tokenize='unicode61');
        CREATE TABLE imports(id TEXT PRIMARY KEY, project TEXT NOT NULL, provider TEXT NOT NULL,
          title TEXT NOT NULL, at TEXT NOT NULL, body TEXT NOT NULL);
        CREATE INDEX imports_scope ON imports(project,at);
        CREATE VIRTUAL TABLE import_fts USING fts5(id UNINDEXED, content, tokenize='unicode61');
        CREATE TABLE events(id TEXT PRIMARY KEY, project TEXT NOT NULL, at TEXT NOT NULL, kind TEXT NOT NULL,
          text TEXT NOT NULL, source TEXT NOT NULL);
        CREATE INDEX events_scope ON events(project,at);
        """;

    internal const string ActivityFilesSchema = """
        CREATE TABLE IF NOT EXISTS activity_files(activity TEXT NOT NULL REFERENCES activity(id) ON DELETE CASCADE,
          project TEXT NOT NULL, path TEXT NOT NULL, PRIMARY KEY(activity,path));
        CREATE INDEX IF NOT EXISTS activity_files_path ON activity_files(project,path);
        """;

    internal static SqliteCommand Command(SqliteConnection connection, string sql, SqliteTransaction? transaction = null, params (string, object?)[] args)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }
    internal static void Execute(SqliteConnection c, string sql, SqliteTransaction? t = null, params (string, object?)[] args)
    { using var command = Command(c, sql, t, args); command.ExecuteNonQuery(); }
    internal static object? Scalar(SqliteConnection c, string sql, SqliteTransaction? t = null, params (string, object?)[] args)
    { using var command = Command(c, sql, t, args); return command.ExecuteScalar(); }

    private static string NormalizePath(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
    }

    public MemoryProject Project(string path)
    {
        var key = NormalizePath(path);
        using var c = Open();
        using var t = c.BeginTransaction();
        Execute(c, "INSERT OR IGNORE INTO projects VALUES($id,$path,$name)", t,
            ("$id", Guid.NewGuid().ToString("N")), ("$path", key), ("$name", new DirectoryInfo(path).Name));
        using var cmd = Command(c, "SELECT id,path,name FROM projects WHERE path=$path", t, ("$path", key));
        using var reader = cmd.ExecuteReader();
        reader.Read();
        var project = new MemoryProject(reader.GetString(0), Path.GetFullPath(path), reader.GetString(2));
        reader.Close();
        t.Commit();
        return project;
    }

    public void RelocateProject(string id, string path)
    {
        using var c = Open();
        using var cmd = Command(c, "UPDATE projects SET path=$path WHERE id=$id", null, ("$path", NormalizePath(path)), ("$id", id));
        if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("Unknown memory project.");
    }

    public IReadOnlyList<MemoryProject> Projects()
    {
        using var c = Open();
        using var cmd = Command(c, "SELECT id,path,name FROM projects ORDER BY name LIMIT 500");
        using var reader = cmd.ExecuteReader();
        var result = new List<MemoryProject>();
        while (reader.Read()) result.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        return result;
    }

    internal string? BoundProjectPath(MemoryGrant grant)
    {
        if (!grant.ReadProject || grant.ProjectId.Length == 0) return null;
        using var c = Open();
        return Scalar(c, "SELECT path FROM projects WHERE id=$id", null, ("$id", grant.ProjectId)) as string;
    }

    internal static void Validate(MemoryRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.Content) || record.Content.Length > 8000 || record.Source is null
            || string.IsNullOrWhiteSpace(record.Source.Reference) || string.IsNullOrWhiteSpace(record.Source.Type)
            || record.Source.Reference.Length > 2048 || record.Source.Label.Length > 500
            || !double.IsFinite(record.Confidence) || record.Confidence is < 0 or > 1
            || !Enum.IsDefined(record.Kind) || !Enum.IsDefined(record.Scope) || !Enum.IsDefined(record.Status)
            || record.Tags is null || record.Entities is null || record.Tags.Length > 32 || record.Entities.Length > 32)
            throw new ArgumentException("Memory needs bounded content, valid metadata and a source.");
        if (record.Source.Type is not ("user" or "file" or "import" or "snapshot" or "session" or "git" or "test" or "document"))
            throw new ArgumentException("Unsupported memory source type. Use user, file, import, snapshot, session, git, test or document.");
        var json = JsonSerializer.Serialize(record, Json.Compact);
        if (json.Length > 20000 || Redactor.Redact(json) != json) throw new ArgumentException("Memory contains secret-like or oversized data. Remove it before saving.");
        if (record.Kind == MemoryKind.TaskState && record.ExpiresAt is null) throw new ArgumentException("Task state must expire.");
    }

    public MemoryRecord Record(MemoryGrant grant, MemoryRecord record)
    {
        grant.DemandWrite(record.Scope);
        Validate(record);
        if (record.Supersedes is not null || record.SupersededBy is not null || record.Status == MemoryStatus.Superseded)
            throw new ArgumentException("Use the supersede operation to replace a record.");
        if ((record.Source.Type is "import" or "snapshot" || record.Source.Reference.StartsWith("snapshot:", StringComparison.Ordinal)) && !grant.ReadImports) throw new UnauthorizedAccessException("History/snapshot source permission denied.");
        if (record.RequiresGlobalContext && !grant.ReadGlobal) throw new UnauthorizedAccessException("Global-context provenance permission denied.");
        if ((record.Source.Type is "import" or "snapshot" || record.Source.Reference.StartsWith("snapshot:", StringComparison.Ordinal)) && record.Scope == MemoryScope.Global) throw new ArgumentException("History/snapshot project data cannot be promoted globally. Write a separate reusable record without private source text.");
        var stored = record with { Id = Guid.NewGuid().ToString("N"), ProjectId = record.Scope == MemoryScope.Global ? "" : grant.ProjectId,
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, LastVerifiedAt = null,
            Status = record.Status == MemoryStatus.Current ? MemoryStatus.NeedsVerification : record.Status };
        using var c = Open();
        using var t = c.BeginTransaction();
        if (stored.Source.Type == "import" && Scalar(c, "SELECT id FROM imports WHERE id=$id AND project=$p", t,
            ("$id", stored.Source.Reference), ("$p", grant.ProjectId)) is null) throw new ArgumentException("Imported source is not in this project.");
        var duplicate = Scalar(c, """
            SELECT body FROM records WHERE project=$p AND scope=$scope AND source=$source AND kind=$kind
            AND status IN (0,1,4) AND (expires IS NULL OR expires>$now)
            AND json_extract(body,'$.content')=$content AND json_extract(body,'$.source.type')=$type
            AND COALESCE(json_extract(body,'$.source.hash'),'')=$hash LIMIT 1
            """, t, ("$p", stored.ProjectId), ("$scope", (int)stored.Scope), ("$source", stored.Source.Reference),
            ("$kind", (int)stored.Kind), ("$now", DateTimeOffset.UtcNow.ToString("O")), ("$content", stored.Content),
            ("$type", stored.Source.Type), ("$hash", stored.Source.Hash ?? "")) as string;
        if (duplicate is not null) { t.Commit(); return JsonSerializer.Deserialize<MemoryRecord>(duplicate, Json.Options)!; }
        SaveRecord(c, t, stored);
        Event(c, t, stored.ProjectId, "recorded", stored.Content, stored.Id);
        t.Commit();
        return stored;
    }

    internal static void SaveRecord(SqliteConnection c, SqliteTransaction t, MemoryRecord item)
    {
        Execute(c, "DELETE FROM semantic_vectors WHERE source=$id", t, ("$id", item.Id));
        Execute(c, """
            INSERT INTO records VALUES($id,$p,$scope,$kind,$status,$expires,$updated,$source,$body)
            ON CONFLICT(id) DO UPDATE SET status=excluded.status,expires=excluded.expires,updated=excluded.updated,body=excluded.body
            """, t, ("$id", item.Id), ("$p", item.ProjectId), ("$scope", (int)item.Scope), ("$kind", (int)item.Kind),
            ("$status", (int)item.Status), ("$expires", item.ExpiresAt?.ToUniversalTime().ToString("O")), ("$updated", item.UpdatedAt.ToUniversalTime().ToString("O")),
            ("$source", item.Source.Reference), ("$body", JsonSerializer.Serialize(item, Json.Compact)));
        Execute(c, "DELETE FROM memory_fts WHERE id=$id", t, ("$id", item.Id));
        Execute(c, "INSERT INTO memory_fts VALUES($id,$text)", t, ("$id", item.Id),
            ("$text", MemoryText.Normalize(item.Content + " " + string.Join(' ', item.Tags) + " " + string.Join(' ', item.Entities))));
    }

    private const string Access = "((scope=0 AND project=$p AND $read=1) OR (scope=1 AND $global=1)) AND ((json_extract(body,'$.source.type') NOT IN ('import','snapshot') AND source NOT LIKE 'snapshot:%') OR $imports=1) AND (COALESCE(json_extract(body,'$.requires_global_context'),0)=0 OR $global=1)";
    private static (string, object?)[] AccessArgs(MemoryGrant g) => [("$p", g.ProjectId), ("$read", g.ReadProject ? 1 : 0), ("$global", g.ReadGlobal ? 1 : 0), ("$imports", g.ReadImports ? 1 : 0)];

    public MemoryRecord? Get(MemoryGrant grant, string id)
    {
        using var c = Open();
        return Get(c, null, grant, id);
    }
    private static MemoryRecord? Get(SqliteConnection c, SqliteTransaction? t, MemoryGrant grant, string id)
    {
        var body = Scalar(c, "SELECT body FROM records WHERE id=$id AND " + Access, t, [.. AccessArgs(grant), ("$id", id)]) as string;
        return body is null ? null : JsonSerializer.Deserialize<MemoryRecord>(body, Json.Options);
    }

    [GeneratedRegex(@"[\p{L}\p{N}_]{2,64}")]
    private static partial Regex Words();
    internal static string Match(string query) => string.Join(" OR ", Words().Matches(MemoryText.Normalize(query[..Math.Min(query.Length, 1000)])).Select(m => m.Value.ToLowerInvariant()).Distinct().Take(12).Select(word => "\"" + word + "\""));

    public IReadOnlyList<MemoryHit> Search(MemoryGrant grant, string query, int limit = 12, bool includeHistory = false)
        => SearchCore(grant, query, limit, includeHistory, null);

    /// <summary>Retrieves records that were in effect at a given time, using the same project and source grants as search.</summary>
    public IReadOnlyList<MemoryHit> SearchAsOf(MemoryGrant grant, string query, DateTimeOffset asOf, int limit = 12)
        => SearchCore(grant, query, limit, false, asOf.ToUniversalTime());

    private IReadOnlyList<MemoryHit> SearchCore(MemoryGrant grant, string query, int limit, bool includeHistory, DateTimeOffset? asOf)
    {
        using var c = Open();
        var match = Match(query);
        // Updated/expiry columns use fixed-width UTC. JSON trims fractional zeros;
        // restore them before comparing new UTC records at the exact transition.
        const string temporal = """
             AND CASE WHEN substr(json_extract(body,'$.created_at'),-6)='+00:00'
                THEN substr(replace(substr(json_extract(body,'$.created_at'),1,length(json_extract(body,'$.created_at'))-6),'.','') || '0000000',1,26)
                    <= replace(substr($at,1,27),'.','')
                ELSE julianday(json_extract(body,'$.created_at')) <= julianday($at) END
             AND (expires IS NULL OR expires > $at)
             AND (status IN (0,1,4) OR (status IN (2,5) AND updated > $at))
             AND COALESCE((SELECT e.kind FROM events e WHERE e.project=records.project AND e.source=records.id
                 AND e.kind IN ('archived','restored') AND e.at <= $at ORDER BY e.at DESC LIMIT 1),'') <> 'archived'
            """;
        var sql = "SELECT body," + (match.Length > 0 ? "bm25(memory_fts)" : "0") + " FROM records "
            + (match.Length > 0 ? "JOIN memory_fts ON memory_fts.id=records.id WHERE memory_fts MATCH $query AND " : "WHERE ")
            + Access + (asOf is not null ? temporal : includeHistory ? "" : " AND status IN (0,1,4) AND (expires IS NULL OR expires>$now)")
            + (match.Length > 0 ? " ORDER BY bm25(memory_fts),records.updated DESC,records.id" : " ORDER BY records.updated DESC,records.id") + " LIMIT $limit";
        using var cmd = Command(c, sql, null, [.. AccessArgs(grant), ("$query", match), ("$now", DateTimeOffset.UtcNow.ToString("O")),
            ("$at", asOf?.ToString("O")), ("$limit", Math.Clamp(limit, 1, 100))]);
        using var reader = cmd.ExecuteReader();
        var result = new List<MemoryHit>();
        while (reader.Read()) result.Add(new(JsonSerializer.Deserialize<MemoryRecord>(reader.GetString(0), Json.Options)!, -reader.GetDouble(1),
            asOf is not null ? "Record in effect at the requested time. Source and verification status reflect the retained record."
            : match.Length > 0 ? "Keyword match within permitted scope; current or verification-needed records preferred." : "Recent record within permitted scope."));
        return result;
    }

    public MemoryRecord Supersede(MemoryGrant grant, string id, MemoryRecord replacement)
    {
        Validate(replacement);
        using var c = Open();
        using var t = c.BeginTransaction();
        var old = Get(c, t, grant, id) ?? throw new UnauthorizedAccessException("Memory unavailable in this scope.");
        grant.DemandWrite(old.Scope);
        if (old.Source.Type is "import" or "snapshot" || old.Source.Reference.StartsWith("snapshot:", StringComparison.Ordinal)) throw new InvalidOperationException("History/snapshot evidence cannot lose its provenance through supersession. Record new current-source evidence separately.");
        if (old.SupersededBy is not null) throw new InvalidOperationException("Memory is already superseded.");
        if (replacement.Source.Type is "import" or "snapshot" || replacement.RequiresGlobalContext) throw new ArgumentException("Use a user or current source reference when superseding.");
        var transition = DateTimeOffset.UtcNow;
        var next = replacement with { Id = Guid.NewGuid().ToString("N"), ProjectId = old.ProjectId, Scope = old.Scope,
            CreatedAt = transition, UpdatedAt = transition, Supersedes = old.Id, SupersededBy = null,
            LastVerifiedAt = null, Status = MemoryStatus.NeedsVerification };
        SaveRecord(c, t, old with { Status = MemoryStatus.Superseded, SupersededBy = next.Id, UpdatedAt = transition });
        SaveRecord(c, t, next);
        Execute(c, "INSERT INTO edges VALUES($p,$a,$b,'superseded_by')", t, ("$p", old.ProjectId), ("$a", old.Id), ("$b", next.Id));
        Event(c, t, old.ProjectId, "superseded", next.Content, next.Id, transition);
        t.Commit();
        return next;
    }

    public void Delete(MemoryGrant grant, string id)
    {
        using var c = Open();
        using var t = c.BeginTransaction();
        var item = Get(c, t, grant, id) ?? throw new UnauthorizedAccessException("Memory unavailable in this scope.");
        grant.DemandWrite(item.Scope);
        DeleteRecord(c, t, id);
        t.Commit();
    }
    internal static void DeleteRecord(SqliteConnection c, SqliteTransaction t, string id)
    {
        Execute(c, "DELETE FROM semantic_vectors WHERE source=$id; DELETE FROM memory_fts WHERE id=$id; DELETE FROM records WHERE id=$id; DELETE FROM events WHERE source=$id", t, ("$id", id));
    }

    internal static void Event(SqliteConnection c, SqliteTransaction t, string project, string kind, string text, string source, DateTimeOffset? at = null) =>
        Execute(c, "INSERT INTO events VALUES($id,$p,$at,$kind,$text,$source)", t, ("$id", Guid.NewGuid().ToString("N")), ("$p", project),
            ("$at", (at ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("O")), ("$kind", kind), ("$text", Redactor.Redact(text[..Math.Min(text.Length, 500)])), ("$source", source));
}
