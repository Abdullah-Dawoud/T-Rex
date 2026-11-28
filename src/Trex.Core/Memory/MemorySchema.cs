using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Trex.Core.Memory;

public static class MemoryText
{
    // Prose-only normalization. Canonical text, paths and symbol identifiers remain unchanged.
    public static string Normalize(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var ch in text.Normalize(NormalizationForm.FormKC))
        {
            if (ch == '\u0640' || ch is >= '\u064b' and <= '\u065f' || ch == '\u0670') continue;
            result.Append(ch switch { 'أ' or 'إ' or 'آ' or 'ٱ' => 'ا', 'ى' => 'ي', _ => char.ToLowerInvariant(ch) });
        }
        return Regex.Replace(result.ToString(), @"\s+", " ").Trim();
    }
}

public sealed partial class MemoryStore
{
    private const string SchemaTwo = """
        CREATE TABLE semantic_generations(id TEXT PRIMARY KEY, project TEXT NOT NULL, profile TEXT NOT NULL, state TEXT NOT NULL, at TEXT NOT NULL);
        CREATE TABLE semantic_vectors(project TEXT NOT NULL, source TEXT NOT NULL REFERENCES records(id) ON DELETE CASCADE,
          generation TEXT NOT NULL REFERENCES semantic_generations(id) ON DELETE CASCADE,
          profile TEXT NOT NULL, hash TEXT NOT NULL, dimensions INTEGER NOT NULL, vector BLOB NOT NULL, at TEXT NOT NULL,
          PRIMARY KEY(source,profile,generation));
        CREATE INDEX semantic_scope ON semantic_vectors(project,profile);
        CREATE TABLE code_index(project TEXT NOT NULL,path TEXT NOT NULL,hash TEXT NOT NULL,body TEXT NOT NULL,PRIMARY KEY(project,path));
        CREATE TABLE knowledge_candidates(id TEXT PRIMARY KEY,project TEXT NOT NULL,source TEXT NOT NULL REFERENCES imports(id) ON DELETE CASCADE,
          state TEXT NOT NULL,body TEXT NOT NULL);
        CREATE INDEX candidates_scope ON knowledge_candidates(project,state);
        CREATE TABLE memory_jobs(id TEXT PRIMARY KEY,project TEXT NOT NULL,body TEXT NOT NULL);
        CREATE TABLE project_epochs(project TEXT PRIMARY KEY,epoch INTEGER NOT NULL);
        CREATE TABLE import_revisions(id TEXT PRIMARY KEY,project TEXT NOT NULL,source TEXT NOT NULL REFERENCES imports(id) ON DELETE CASCADE,
          hash TEXT NOT NULL,body TEXT NOT NULL);
        """;

    internal long ProjectEpoch(string project)
    { using var c = Open(); return ProjectEpoch(c, null, project); }
    internal static long ProjectEpoch(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction? t, string project)
        => Convert.ToInt64(Scalar(c, "SELECT COALESCE((SELECT epoch FROM project_epochs WHERE project=$p),0)", t, ("$p", project)));

    private static void RebuildProseIndex(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction t)
    {
        Execute(c, "DELETE FROM memory_fts", t);
        using var command = Command(c, "SELECT body FROM records", t);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var item = System.Text.Json.JsonSerializer.Deserialize<MemoryRecord>(reader.GetString(0), Json.Options)!;
            Execute(c, "INSERT INTO memory_fts VALUES($id,$text)", t, ("$id", item.Id),
                ("$text", MemoryText.Normalize(item.Content + " " + string.Join(' ', item.Tags) + " " + string.Join(' ', item.Entities))));
        }
        reader.Close();
        foreach (var (table, index) in new[] { ("imports", "import_fts"), ("activity", "activity_fts") })
        {
            Execute(c, "DELETE FROM " + index, t);
            using var sourceCommand = Command(c, "SELECT id,body FROM " + table, t);
            using var sources = sourceCommand.ExecuteReader();
            while (sources.Read())
            {
                string text;
                if (table == "imports")
                {
                    var source = System.Text.Json.JsonSerializer.Deserialize<ImportedConversation>(sources.GetString(1), Json.Options)!;
                    text = source.Title + "\n" + string.Join('\n', source.Messages.Select(m => m.Text));
                }
                else
                {
                    var activity = System.Text.Json.JsonSerializer.Deserialize<AgentLedgerEntry>(sources.GetString(1), Json.Options)!;
                    text = activity.Task + " " + activity.Result;
                }
                Execute(c, "INSERT INTO " + index + " VALUES($id,$text)", t, ("$id", sources.GetString(0)), ("$text", MemoryText.Normalize(text)));
            }
        }
    }

    private FileStream MaintenanceLease(bool exclusive)
    {
        var start = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(DatabasePath + ".maintenance", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                exclusive ? FileShare.None : FileShare.ReadWrite); }
            catch (IOException) when (start.Elapsed < TimeSpan.FromSeconds(5)) { Thread.Sleep(20); }
        }
    }
}
