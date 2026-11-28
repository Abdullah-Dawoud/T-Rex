using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trex.Core;
using Trex.Core.Memory;
using Microsoft.Data.Sqlite;

string Option(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : throw new ArgumentException("Missing " + name); }
if (args.Contains("--temporal"))
{
    TemporalBench.Run(Option("--output"));
    return;
}
var bundle = Option("--bundle"); var corpusPath = Option("--corpus"); var output = Option("--output");
var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, ".bench-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var startup = Stopwatch.StartNew();
using var provider = new OnnxMemoryEmbedding(bundle);
var loadMs = startup.Elapsed.TotalMilliseconds;
using var corpus = JsonDocument.Parse(File.ReadAllText(corpusPath));
var store = new MemoryStore(Path.Combine(root, "evaluation.db")) { EmbeddingProvider = provider };
var grant = MemoryGrant.User(store.Project(root).Id);
var originalIds = new Dictionary<string, string>();
foreach (var doc in corpus.RootElement.GetProperty("documents").EnumerateArray())
{
    var record = store.Record(grant, new MemoryRecord { Content = doc.GetProperty("text").GetString()!, Source = new("user", doc.GetProperty("id").GetString()!, "Synthetic labeled evaluation") });
    originalIds[record.Id] = record.Source.Reference;
}
startup.Restart(); var indexed = await store.RebuildSemanticAsync(grant); var indexingMs = startup.Elapsed.TotalMilliseconds;
var measurements = new List<object>();
foreach (var query in corpus.RootElement.GetProperty("queries").EnumerateArray())
{
    var relevant = query.GetProperty("relevant").EnumerateArray().Select(x => x.GetString()!).ToHashSet();
    foreach (var mode in Enum.GetValues<MemorySearchMode>())
    {
        var timer = Stopwatch.StartNew();
        var result = await store.SearchAdvancedAsync(grant, query.GetProperty("text").GetString()!, mode, 10);
        var ids = result.Hits.Select(h => originalIds[h.Record.Id]).ToArray();
        var rank = Array.FindIndex(ids, relevant.Contains);
        measurements.Add(new { id = query.GetProperty("id").GetString(), group = query.GetProperty("group").GetString(), split = query.GetProperty("split").GetString(),
            critical = query.GetProperty("critical").GetBoolean(), mode, effective = result.EffectiveMode, recall5 = rank is >= 0 and < 5 ? 1.0 : 0,
            ndcg10 = rank >= 0 ? 1.0 / Math.Log2(rank + 2) : 0, rank = rank + 1, milliseconds = timer.Elapsed.TotalMilliseconds,
            result.InferenceMilliseconds, result.LookupMilliseconds, result.FallbackReason, results = ids });
    }
    Console.WriteLine(query.GetProperty("id").GetString());
}
var scaleResults = new List<object>();
if (args.Contains("--scale"))
{
    using var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = store.DatabasePath, Pooling = false }.ToString()); source.Open();
    var templates = new List<(string Body, string Content, byte[] Vector, string Profile)>();
    using (var command = source.CreateCommand())
    {
        command.CommandText = "SELECT r.body,v.vector,v.profile FROM records r JOIN semantic_vectors v ON v.source=r.id";
        using var reader = command.ExecuteReader();
        while (reader.Read()) { var record = JsonSerializer.Deserialize<MemoryRecord>(reader.GetString(0), Json.Options)!; templates.Add((reader.GetString(0), record.Content, (byte[])reader.GetValue(1), reader.GetString(2))); }
    }
    foreach (var size in new[] { 10000, 50000, 100000 })
    {
        var path = Path.Combine(root, "scale-" + size + ".db"); var scaled = new MemoryStore(path) { EmbeddingProvider = provider };
        var sg = MemoryGrant.User(scaled.Project(root).Id); var seed = Stopwatch.StartNew();
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            c.Open(); using var t = c.BeginTransaction();
            void Execute(string sql) { using var cmd = c.CreateCommand(); cmd.Transaction = t; cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
            Execute("INSERT INTO semantic_generations VALUES('benchmark','" + sg.ProjectId + "','" + templates[0].Profile + "','active','2026-10-20T00:00:00Z')");
            using var recordCmd = c.CreateCommand(); recordCmd.Transaction = t; recordCmd.CommandText = "INSERT INTO records VALUES($id,$p,0,0,1,NULL,$at,'benchmark',$body)";
            using var fts = c.CreateCommand(); fts.Transaction = t; fts.CommandText = "INSERT INTO memory_fts VALUES($id,$text)";
            using var vector = c.CreateCommand(); vector.Transaction = t; vector.CommandText = "INSERT INTO semantic_vectors VALUES($p,$id,'benchmark',$profile,$hash,384,$vector,$at)";
            for (var i = 0; i < size; i++)
            {
                var template = templates[i % templates.Count];
                var item = new MemoryRecord { Id = i.ToString(), ProjectId = sg.ProjectId, Content = template.Content, Source = new("user", "benchmark", "Synthetic scale repetition") };
                recordCmd.Parameters.Clear(); recordCmd.Parameters.AddWithValue("$id", item.Id); recordCmd.Parameters.AddWithValue("$p", sg.ProjectId); recordCmd.Parameters.AddWithValue("$at", item.UpdatedAt.ToString("O")); recordCmd.Parameters.AddWithValue("$body", JsonSerializer.Serialize(item, Json.Compact)); recordCmd.ExecuteNonQuery();
                fts.Parameters.Clear(); fts.Parameters.AddWithValue("$id", item.Id); fts.Parameters.AddWithValue("$text", MemoryText.Normalize(item.Content)); fts.ExecuteNonQuery();
                vector.Parameters.Clear(); vector.Parameters.AddWithValue("$p", sg.ProjectId); vector.Parameters.AddWithValue("$id", item.Id); vector.Parameters.AddWithValue("$profile", template.Profile);
                vector.Parameters.AddWithValue("$hash", Hash(item.Content + "\n\n")); vector.Parameters.AddWithValue("$vector", template.Vector); vector.Parameters.AddWithValue("$at", item.UpdatedAt.ToString("O")); vector.ExecuteNonQuery();
            }
            t.Commit(); using var checkpoint = c.CreateCommand(); checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)"; checkpoint.ExecuteNonQuery();
        }
        var seedMs = seed.Elapsed.TotalMilliseconds;
        foreach (var mode in Enum.GetValues<MemorySearchMode>())
        {
            var times = new List<double>(); var inference = new List<double>(); var lookup = new List<double>();
            for (var run = 0; run < 4; run++)
            {
                var timer = Stopwatch.StartNew(); var result = await scaled.SearchAdvancedAsync(sg, "payment certificate", mode, 8);
                if (mode != MemorySearchMode.Lexical && result.EffectiveMode != mode) throw new InvalidOperationException(result.FallbackReason);
                if (result.Hits.Count == 0) throw new InvalidOperationException("Scale query returned no results.");
                times.Add(timer.Elapsed.TotalMilliseconds); inference.Add(result.InferenceMilliseconds); lookup.Add(result.LookupMilliseconds);
            }
            scaleResults.Add(new { size, mode, seedMilliseconds = seedMs, databaseBytes = new FileInfo(path).Length,
                firstQueryMilliseconds = times[0], warmMilliseconds = times.Skip(1).ToArray(), inferenceMilliseconds = inference, lookupMilliseconds = lookup,
                processWorkingSet = Process.GetCurrentProcess().WorkingSet64, note = "48 real document vectors repeated to isolate storage/lookup scaling. Seeding excludes inference; this is not 100k unique-document model throughput. OS cache not flushed." });
        }
        Console.WriteLine("scale " + size);
    }
}
var summary = new { model = provider.Profile, corpusSha256 = Hash(File.ReadAllText(corpusPath)), loadMilliseconds = loadMs, indexingMilliseconds = indexingMs,
    indexed, measurements, scaleResults, peakProcessBytes = Process.GetCurrentProcess().PeakWorkingSet64,
    platform = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier, processorCount = Environment.ProcessorCount,
    runtime = Environment.Version.ToString(), artifactBytes = Directory.GetFiles(bundle).Sum(f => new FileInfo(f).Length),
    limitation = "Synthetic relevance corpus; no independent native platform runs, no full HF tokenizer runtime parity, no real-agent rediscovery savings claim.", databaseDirectory = root };
await File.WriteAllTextAsync(output, JsonSerializer.Serialize(summary, Json.Options));
Console.WriteLine(output);
static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
