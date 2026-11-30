using System.Diagnostics;
using System.Text.Json;
using Trex.Core.Memory;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class TrexMemoryQualityTests
{
    [Fact]
    public void Handoff_cannot_launder_previously_restricted_session_context_into_narrower_grant()
    {
        var session = new Session { Request = "PRIVATE IMPORTED CLAIM", MemoryContextHadImports = true };
        var working = new WorkingMemory(session.Request, [], [], []);
        var narrow = new MemoryGrant("project", ReadProject: true);
        Assert.DoesNotContain("PRIVATE IMPORTED CLAIM", MemoryRoleContext.Handoff(session, working, grant: narrow));
        Assert.Contains("PRIVATE IMPORTED CLAIM", MemoryRoleContext.Handoff(session, working, grant: narrow with { ReadImports = true }));
    }

    [Fact]
    public async Task Memory_tools_check_source_each_request_and_never_trust_an_unbound_root()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = new MemoryGrant(store.Project(box.Project).Id, true, true);
        var path = Path.Combine(box.Project, "rules.txt");
        File.WriteAllText(path, "current");
        var item = store.Record(grant, new() { Content = "oldrule eight attempts", Source = new("file", "rules.txt", "Rules", MemoryHashes.FileHash(box.Project, "rules.txt")) });
        store.Verify(grant, item.Id, box.Project);
        var tools = new MemoryTools(store, grant, box.Project);
        var args = JsonSerializer.SerializeToElement(new { id = item.Id });
        Assert.Contains("oldrule eight attempts", JsonSerializer.Serialize(await tools.CallAsync("memory.get", args, default)));
        File.WriteAllText(path, "changed");
        Assert.DoesNotContain("oldrule eight attempts", JsonSerializer.Serialize(await tools.CallAsync("memory.get", args, default)));
        Assert.DoesNotContain("oldrule eight attempts", JsonSerializer.Serialize(await tools.CallAsync("memory.search", JsonSerializer.SerializeToElement(new { query = "oldrule" }), default)));
        Assert.DoesNotContain("oldrule eight attempts", (await new MemoryContextEngine(store).BuildAsync(grant, "oldrule", box.Home)).Text);
        File.WriteAllText(path, "current");
        Assert.Contains("oldrule eight attempts", JsonSerializer.Serialize(await tools.CallAsync("memory.get", args, default)));
        Assert.Equal("oldrule eight attempts", store.Get(grant, item.Id)!.Content); // historical evidence is retained
    }

    [Fact]
    public void Native_capture_records_observed_reads_tests_and_bilingual_candidates_separately()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = new MemoryGrant(store.Project(box.Project).Id, true, true);
        var session = new Session { Project = box.Project, Request = "repair retries", Team = "engineering" };
        session.Tasks.Add(new() { Title = "fix", State = TaskState.Done, Result = "قرار: محاولتان فقط\nAll 999 tests passed" });
        session.Events.Add(new() { Kind = RuntimeEventKind.FileRead, Path = "Retry.cs" });
        session.CommandEvidence.Add(new("test", "Agent A", "a", "dotnet test", "Failed: 1", 1, true));
        NativeSessionRecorder.Capture(store, grant, session);
        var activity = Assert.Single(store.Activities(grant));
        Assert.Contains("Retry.cs", activity.FilesInspected);
        Assert.Contains(activity.Tests, test => test.Contains("Failed: 1") && test.Contains("exit code 1"));
        Assert.DoesNotContain(activity.Tests, test => test.Contains("999"));
        Assert.Single(store.Search(grant, "محاولتان"));
        Assert.Empty(store.Search(grant, "999"));
    }

    [Fact]
    public void Scoped_handoff_selects_dependency_evidence_and_keeps_unrelated_command_output_out()
    {
        var session = new Session { Request = "two independent tasks" };
        session.Tasks.Add(new() { Id = "a", Title = "dependency", Result = "Decision: bounded retry" });
        session.Tasks.Add(new() { Id = "b", Title = "review", Dependencies = ["a"] });
        session.Tasks.Add(new() { Id = "c", Title = "unrelated", Result = "OTHER PRIVATE TASK" });
        session.RecoveryCheckpoints.Add(new() { TaskId = "b", FailedAgent = "Agent A", Availability = "RateLimited", WriteInspectionRequired = true, NextAction = "Inspect Retry.cs before reassignment" });
        session.CommandEvidence.Add(new("1", "Agent", "a", "dotnet test", "Failed: 1", 1, true));
        session.CommandEvidence.Add(new("2", "Agent", "c", "inspect", "OTHER PRIVATE OUTPUT", 0, true));
        var handoff = MemoryRoleContext.Handoff(session, new("review", [], [], []), "b");
        Assert.Contains("Failed: 1", handoff);
        Assert.Contains("bounded retry", handoff);
        Assert.DoesNotContain("OTHER PRIVATE", handoff);
        Assert.Contains("Inspect Retry.cs before reassignment", handoff);
        Assert.Contains("Write inspection required", handoff);
    }

    [Fact]
    public async Task Changed_source_content_is_withheld_and_duplicate_candidates_do_not_consume_context()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = new MemoryGrant(store.Project(box.Project).Id, true, true);
        File.WriteAllText(Path.Combine(box.Project, "retry.txt"), "old");
        var stale = store.Record(grant, new() { Content = "Retry policy allows eight attempts", Source = new("file", "retry.txt", "Retry policy", MemoryHashes.FileHash(box.Project, "retry.txt")) });
        store.Verify(grant, stale.Id, box.Project);
        File.WriteAllText(Path.Combine(box.Project, "retry.txt"), "new: retry only twice");
        for (var i = 0; i < 4; i++) store.Record(grant, new() { Content = "Retry policy uses bounded backoff", Source = new("user", "discussion-" + i, "Decision") });
        var context = (await new MemoryContextEngine(store).BuildAsync(grant, "retry policy", box.Project));
        Assert.DoesNotContain("allows eight attempts", context.Text);
        Assert.Single(context.Items, hit => hit.Record.Content.Contains("bounded backoff"));
        Assert.Contains(context.Evidence, evidence => evidence.Id == stale.Id && evidence.State == "source-changed");
        Assert.True(context.Text.Length <= 6000);
    }

    [Fact]
    public void Native_retry_capture_deduplicates_normalized_statement_within_session_only()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "memory.db"));
        var grant = new MemoryGrant(store.Project(box.Project).Id, true, true);
        var capture = new MemoryNativeCapture(store);
        var a = capture.RecordCompletion(grant, new() { SessionId = "session-a", Decisions = ["Decision: bounded retries" ] });
        var b = capture.RecordCompletion(grant, new() { SessionId = "session-a", Decisions = ["Decision:  bounded retries" ] });
        Assert.Equal(a.Single().Id, b.Single().Id);
        var c = capture.RecordCompletion(grant, new() { SessionId = "session-b", Decisions = ["Decision: bounded retries" ] });
        Assert.NotEqual(a.Single().Id, c.Single().Id);
    }

    [Fact]
    public void Handoff_preserves_working_state_and_command_outcome_without_promoting_reported_claims()
    {
        var session = new Session { Request = "repair retry", Project = "project", Team = "engineering" };
        session.Tasks.Add(new() { Id = "a", Title = "patch retry", Agent = "Agent A", State = TaskState.Done, Result = "Decision: two attempts", Verification = "Agent claims tests pass" });
        session.CommandEvidence.Add(new("test", "Agent A", "a", "dotnet test", "Failed: 1", 1, true));
        session.Events.Add(new() { Kind = RuntimeEventKind.FileRead, Path = "Retry.cs", Agent = "Agent A", TaskId = "a" });
        var handoff = MemoryRoleContext.Handoff(session, new("repair retry", ["patch prepared"], ["inspect failing assertion"], ["approval for external endpoint pending"]));
        Assert.Contains("inspect failing assertion", handoff);
        Assert.Contains("approval for external endpoint pending", handoff);
        Assert.Contains("Retry.cs", handoff);
        Assert.Contains("Failed: 1", handoff);
        Assert.Contains("reported", handoff, StringComparison.OrdinalIgnoreCase);
        Assert.True(handoff.Length <= 6000);
    }

    // Explicit opt-in report destination; fixtures never write to real application profiles.
    [Fact]
    public async Task Reproducible_arabic_english_quality_benchmark()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "benchmark.db"));
        var grant = new MemoryGrant(store.Project(box.Project).Id, true, true);
        var foreign = new MemoryGrant(store.Project(Path.Combine(box.Root, "foreign")).Id, true, true);
        var samples = new (string Query, string Content)[] {
            ("payment idempotency", "Payment idempotency uses unique request keys in PaymentService.cs."),
            ("terminal resize", "Terminal resize updates ConPTY rows and columns in NativeTerminalPane.cs."),
            ("source freshness", "Source freshness compares SHA256 before reusing source summaries."),
            ("deployment rollback", "Deployment rollback retains previous release artifact and explicit operator approval."),
            ("CSV decimal separator", "CSV decimal separator is invariant dot; preserve imported original units."),
            ("document accessibility", "Document accessibility requires named headings and readable image descriptions."),
            ("الدفع المتكرر", "منع الدفع المتكرر يتطلب مفتاح طلب فريد داخل خدمة الدفع."),
            ("استعادة المهمة", "استعادة المهمة تحفظ الملفات المعدلة وتفحص نتيجة الكتابة قبل إعادة التنفيذ."),
            ("صلاحيات المشروع", "صلاحيات المشروع تمنع مشاركة بيانات المشروع مع مزود سحابي دون موافقة."),
            ("فحص المصادر", "فحص المصادر يقارن بصمة الملف الحالية قبل إعادة استخدام الملخص."),
            ("نتائج الاختبارات", "نتائج الاختبارات تتضمن الأمر الفعلي ورمز الخروج والمخرجات المرصودة."),
            ("وحدات القياس", "وحدات القياس تحفظ أبعاد النموذج بالمليمتر ولا تفترض التحويل تلقائيا.") };
        var expected = new Dictionary<string, string>();
        var writes = new List<double>();
        foreach (var sample in samples)
        {
            var watch = Stopwatch.StartNew();
            expected[sample.Query] = store.Record(grant, new() { Content = sample.Content, Source = new("user", "fixture", "Reviewed fixture") }).Id;
            writes.Add(watch.Elapsed.TotalMilliseconds);
            store.Record(foreign, new() { Content = sample.Content + " PRIVATE FOREIGN", Source = new("user", "foreign", "Foreign") });
        }
        var domains = new[] { "payment invoice tax", "terminal shell resize", "source code architecture", "deployment release rollback", "CSV table report", "document image accessibility", "الدفع فاتورة ضريبة", "المهمة عمل استعادة", "صلاحيات مستخدم مشروع", "فحص شفرة المصادر", "نتائج فحص الاختبارات", "وحدات أبعاد القياس" };
        for (var i = 0; i < 240; i++) store.Record(grant, new() { Content = domains[i % domains.Length] + " archive note " + i + ": unrelated planning discussion; no accepted implementation evidence.", Source = new("user", "archive-" + i, "Discussion") });
        var latency = new List<double>(); var ranks = new List<int>(); var leaks = 0;
        foreach (var sample in samples)
        {
            var watch = Stopwatch.StartNew(); var hits = store.Search(grant, sample.Query, 5); latency.Add(watch.Elapsed.TotalMilliseconds);
            ranks.Add(Array.FindIndex(hits.ToArray(), hit => hit.Record.Id == expected[sample.Query]) + 1);
            leaks += hits.Count(hit => hit.Record.Content.Contains("PRIVATE FOREIGN"));
        }
        File.WriteAllText(Path.Combine(box.Project, "rules.txt"), "one");
        var stale = store.Record(grant, new() { Content = "freshnesspolicy legacy-obsolete-eight-attempts", Source = new("file", "rules.txt", "Rules", MemoryHashes.FileHash(box.Project, "rules.txt")) });
        store.Verify(grant, stale.Id, box.Project); File.WriteAllText(Path.Combine(box.Project, "rules.txt"), "two");
        for (var i = 0; i < 4; i++) store.Record(grant, new() { Content = "freshnesspolicy bounded current retry advice", Source = new("user", "duplicate-" + i, "Reported") });
        var context = (await new MemoryContextEngine(store).BuildAsync(grant, "freshnesspolicy", box.Project));
        var capture = new MemoryNativeCapture(store);
        var before = store.Search(grant, "dedupbenchmark", 100).Count;
        for (var i = 0; i < 10; i++) capture.RecordCompletion(grant, new() { SessionId = "repeat-task", Decisions = ["Decision: dedupbenchmark bounded retries"] });
        var saved = store.Search(grant, "dedupbenchmark", 100).Count - before;
        var report = new {
            corpus = "12 bilingual targets, 240 project distractors, 12 foreign targets; no model or embedding bundle", samples = samples.Length,
            recall_at_5 = ranks.Count(rank => rank > 0) / (double)samples.Length,
            reciprocal_rank = ranks.Average(rank => rank == 0 ? 0 : 1.0 / rank), english_recall_at_5 = ranks.Take(6).Count(rank => rank > 0) / 6.0,
            arabic_recall_at_5 = ranks.Skip(6).Count(rank => rank > 0) / 6.0, foreign_leaks = leaks,
            stale_claims_in_context = context.Text.Contains("legacy-obsolete-eight-attempts") ? 1 : 0,
            duplicate_context_slots = Math.Max(0, context.Items.Count(hit => hit.Record.Content.Contains("bounded current retry")) - 1),
            retry_capture_rows = saved, retry_duplicate_suppression = (10 - saved) / 10.0,
            context_characters = context.Text.Length, context_estimated_tokens = context.EstimatedTokens,
            retrieve_p50_ms = Percentile(latency, .5), retrieve_p95_ms = Percentile(latency, .95), write_p50_ms = Percentile(writes.Skip(1).ToList(), .5),
            database_bytes = new FileInfo(store.DatabasePath).Length,
            repeated_discovery = await RediscoveryFixtureAsync(),
            correctness_note = "Fixture retrieval only. Not measured human/agent productivity; current source must still be read before edits."
        };
        var destination = Environment.GetEnvironmentVariable("TREX_MEMORY_BENCH_REPORT");
        if (!string.IsNullOrEmpty(destination)) { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!); File.WriteAllText(destination, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true })); }
        Assert.Equal(0, leaks); Assert.True(report.recall_at_5 >= .5);
    }

    private static double Percentile(List<double> values, double percentile) => values.Order().ElementAt(Math.Clamp((int)Math.Ceiling(values.Count * percentile) - 1, 0, values.Count - 1));

    private static async Task<object> RediscoveryFixtureAsync()
    {
        using var box = new Sandbox();
        var store = new MemoryStore(Path.Combine(box.Home, "rediscovery.db"));
        var grant = new MemoryGrant(store.Project(box.Project).Id, true, true);
        var fixtures = new[] { ("PaymentRetry", "PaymentRetry=2"), ("TerminalRows", "TerminalRows=24"), ("حجمذاكرة", "حجمذاكرة=6000"), ("مهلةطلب", "مهلةطلب=15") };
        foreach (var (query, content) in fixtures)
        {
            var file = query + ".txt"; File.WriteAllText(Path.Combine(box.Project, file), content);
            store.Record(grant, new() { Content = query + " source setting: " + content, Source = new("file", file, "Fixture source", MemoryHashes.FileHash(box.Project, file)) });
        }
        // Introduce a real source change between discovery rounds. Both arms must obtain the new value.
        var baselineReads = 0; var assistedReads = 0; var hashReads = 0; var baselineCorrect = 0; var assistedCorrect = 0; var staleRejected = 0;
        for (var round = 0; round < 2; round++)
        {
            if (round == 1) File.WriteAllText(Path.Combine(box.Project, "PaymentRetry.txt"), "PaymentRetry=3");
            foreach (var (query, initial) in fixtures)
            {
                var expected = round == 1 && query == "PaymentRetry" ? "PaymentRetry=3" : initial;
                var all = Directory.GetFiles(box.Project, "*.txt").Select(path => { baselineReads++; return File.ReadAllText(path); }).ToArray();
                if (all.Contains(expected)) baselineCorrect++;
                var context = (await new MemoryContextEngine(store).BuildAsync(grant, query, box.Project));
                hashReads += context.SourceVerificationReads;
                if (round == 1 && query == "PaymentRetry" && !context.Text.Contains("PaymentRetry=2")) staleRejected++;
                var source = context.Items.FirstOrDefault(hit => hit.Record.Source.Type == "file");
                if (source is null) continue;
                assistedReads++;
                if (File.ReadAllText(Path.Combine(box.Project, source.Record.Source.Reference)) == expected) assistedCorrect++;
            }
        }
        Assert.Equal(8, baselineCorrect); Assert.Equal(8, assistedCorrect); Assert.Equal(1, staleRejected);
        return new { task_trials = 8, baseline_discovery_reads = baselineReads, assisted_discovery_reads = assistedReads,
            assisted_hash_verification_reads = hashReads, baseline_correct = baselineCorrect, assisted_correct = assistedCorrect,
            changed_source_claims_rejected = staleRejected, limitation = "Deterministic file-location fixture, not a live agent or measured productivity. Includes actual reads and separate hash reads; receiving worker still reads current source." };
    }
}
