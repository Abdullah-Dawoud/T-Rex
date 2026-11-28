using System.Diagnostics;
using System.Text.Json;
using Trex.Core.Memory;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;

internal static class TemporalBench
{
    internal static void Run(string output)
    {
        var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, ".temporal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var store = new MemoryStore(Path.Combine(root, "memory.db"));
        var one = MemoryGrant.User(store.Project(root).Id) with { ReadGlobal = false, ReadImports = false, ReadCode = false };
        var other = MemoryGrant.User(store.Project(Path.Combine(root, "other")).Id);
        static MemoryRecord Record(string content, string id) => new() { Kind = MemoryKind.Decision, Content = content, Source = new("user", id, "Synthetic fixture") };
        var seed = Stopwatch.StartNew();
        for (var i = 0; i < 400; i++)
        {
            store.Record(one, Record($"build workflow background note {i} " + new string('x', 110), $"noise-{i}"));
            store.Record(other, Record($"build workflow private note {i}", $"other-{i}"));
        }
        var currentExpected = new string[40];
        var pastExpected = new string[40];
        var asOf = new DateTimeOffset[40];
        for (var i = 0; i < 40; i++)
        {
            var key = $"fixturekey{i}";
            var old = store.Record(one, Record($"{key} = old", $"old-{i}"));
            store.Record(other, Record($"{key} = private", $"private-{i}"));
            var current = store.Supersede(one, old.Id, Record($"{key} = new", $"new-{i}"));
            pastExpected[i] = old.Id;
            currentExpected[i] = current.Id;
            asOf[i] = current.CreatedAt.AddTicks(-1);
        }
        var seedMs = seed.Elapsed.TotalMilliseconds;
        _ = store.Search(one, "fixturekey0");
        _ = store.SearchAsOf(one, "fixturekey0", asOf[0]);
        var currentTimes = new List<double>();
        var pastTimes = new List<double>();
        var currentTop1 = 0;
        var pastTop1 = 0;
        var pastUsingCurrentTop1 = 0;
        var leaked = 0;
        for (var sample = 0; sample < 200; sample++)
        {
            var i = sample % asOf.Length;
            var q = $"fixturekey{i}";
            var start = Stopwatch.GetTimestamp();
            var current = store.Search(one, q);
            currentTimes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            start = Stopwatch.GetTimestamp();
            var past = store.SearchAsOf(one, q, asOf[i]);
            pastTimes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            currentTop1 += current.FirstOrDefault()?.Record.Id == currentExpected[i] ? 1 : 0;
            pastTop1 += past.FirstOrDefault()?.Record.Id == pastExpected[i] ? 1 : 0;
            pastUsingCurrentTop1 += current.FirstOrDefault()?.Record.Id == pastExpected[i] ? 1 : 0;
            leaked += current.Concat(past).Count(hit => hit.Record.ProjectId != one.ProjectId);
        }
        var context = new MemoryContextEngine(store);
        var full = context.Build(one, "build workflow", root, 6000);
        var compact = context.Build(one, "build workflow", root, 1200);
        var recovered = 0;
        var reviewRequired = 0;
        var completedPreserved = 0;
        var recoveryTimes = new List<double>();
        var sessions = new SessionStore(Path.Combine(root, "sessions"));
        for (var i = 0; i < 20; i++)
        {
            var session = new Session { Project = root, Status = SessionStatus.Running, Tasks =
            [
                new() { Id = "finished", State = TaskState.Done },
                new() { Id = "waiting", State = TaskState.Waiting, Dependencies = ["finished"], AffectedFiles = ["a.txt"] },
                new() { Id = "started", State = TaskState.Running, Attempts = 1, AffectedFiles = ["b.txt"] },
            ] };
            session.Dispatches.Add(new InvocationCheckpoint { TaskId = "started" });
            sessions.Save(session);
            var start = Stopwatch.GetTimestamp();
            sessions.MarkInterrupted();
            recoveryTimes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            var saved = sessions.Load(session.Id)!;
            if (saved.Tasks.Single(t => t.Id == "waiting").QueuedAtInterruption) recovered++;
            if (saved.RecoveryCheckpoints.Any(cp => cp.TaskId == "started" && cp.WriteInspectionRequired)) reviewRequired++;
            if (saved.Tasks.Single(t => t.Id == "finished").State == TaskState.Done) completedPreserved++;
        }
        static object Percentiles(List<double> samples)
        {
            samples.Sort();
            return new { p50_ms = samples[(samples.Count + 1) / 2 - 1], p95_ms = samples[(int)Math.Ceiling(samples.Count * .95) - 1] };
        }
        using var process = Process.GetCurrentProcess();
        var result = new
        {
            fixture = "Synthetic SQLite only; no provider, embedding model, GPU, or desktop",
            records = 920, seed_ms = seedMs, database_bytes = new FileInfo(store.DatabasePath).Length,
            lookup = new { samples = 200, currentTop1, pastTop1, pastUsingCurrentTop1, leaked, current = Percentiles(currentTimes), temporal = Percentiles(pastTimes) },
            context = new { default_chars = full.Text.Length, bounded_chars = compact.Text.Length, default_estimated_tokens = full.EstimatedTokens, bounded_estimated_tokens = compact.EstimatedTokens },
            recovery = new { sessions = 20, recovered, reviewRequired, completedPreserved, latency = Percentiles(recoveryTimes) },
            peak_working_set_mib = process.PeakWorkingSet64 / 1048576d,
        };
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(output, json);
        Console.WriteLine(json);
        if (currentTop1 != 200 || pastTop1 != 200 || leaked != 0 || recovered != 20 || reviewRequired != 20 || completedPreserved != 20)
            throw new InvalidOperationException("Temporal benchmark fixture failed its correctness checks.");
    }
}
