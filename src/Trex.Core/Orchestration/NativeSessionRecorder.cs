using System.Text.RegularExpressions;
using Trex.Core.Memory;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

/// <summary>Recoverable project activity capture from retained session evidence; never calls a model.</summary>
public static class NativeSessionRecorder
{
    public static void Capture(MemoryStore store, MemoryGrant grant, Session session)
    {
        grant.DemandRead(MemoryScope.Project);
        if (session.Projectless || store.Project(session.Project).Id != grant.ProjectId)
            throw new UnauthorizedAccessException("Session does not belong to the selected memory project.");
        AgentLedgerEntry summary;
        lock (session)
        {
            var text = session.Tasks.Select(task => ExecutorReply.ResultText(task.Result))
                .Concat(session.Messages.Where(message => message.Type == MessageType.Result).Select(message => ExecutorReply.ResultText(message.Text)));
            var decisions = text.SelectMany(value => value.Split('\n')).Select(line => line.Trim())
                .Where(line => Regex.IsMatch(line, @"^(?:[-*]\s*)?(Decision|Constraint|Lesson|Architecture|Bug|Remaining|قرار|قيد|درس|مشكلة|متبقي):", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                .Distinct(StringComparer.Ordinal).Take(10).Select(value => Bound(value, 500)).ToArray();
            summary = new()
            {
                Id = "session-" + session.Id, Agent = "Trex", SessionId = session.Id, Task = Bound(session.Request, 1000),
                StartedAt = session.CreatedAt, EndedAt = session.UpdatedAt,
                FilesChanged = session.Changes.Select(change => Bound(change.Path, 240)).Distinct().Take(40).ToArray(),
                FilesInspected = session.Events.Where(item => item.Kind == RuntimeEventKind.FileRead).Select(item => Bound(item.Path, 240)).Where(path => path.Length > 0).Distinct().Take(30).ToArray(),
                Tools = session.Skills.Take(20).Select(value => Bound(value, 100)).ToArray(),
                Commands = session.CommandEvidence.Select(item => Bound(item.Command, 250)).Distinct().Take(15).ToArray(),
                Tests = session.CommandEvidence.Where(item => MemoryTestEvidence.IsTest(item.Command)).Take(10).Select(MemoryTestEvidence.Describe).ToArray(),
                Result = Bound(session.Outcome?.Reason ?? "", 1500), Decisions = decisions,
                Failures = session.Tasks.Where(task => task.Error.Length > 0).Select(task => Bound(task.Error, 400)).Take(10).ToArray(),
                Remaining = session.Tasks.Where(task => task.State != TaskState.Done).Select(task => Bound(task.Label + ": " + task.State, 200)).Take(20).ToArray(),
                Completed = SessionStatusText.IsSuccessful(session.Status),
                UsesImportedHistory = grant.ReadImports || session.MemoryContextHadImports || session.MemoryUses.Any(use => use.Context.Items.Any(hit => hit.Record.Source.Type == "import")),
                UsesGlobalMemory = grant.ReadGlobal || session.MemoryContextHadGlobal || session.MemoryUses.Any(use => use.Context.Items.Any(hit => hit.Record.Scope == MemoryScope.Global || hit.Record.RequiresGlobalContext)),
                TaskCategory = session.Team,
            };
        }
        // Operational capture is Trex-owned under the enabled project activity policy.
        // This grant never reaches an agent or durable candidate extraction.
        var operational = grant with { WriteProject = true };
        if (!store.Activities(operational, "", 100).Any(entry => entry.Id == summary.Id))
        {
            try { store.RecordActivity(operational, summary); }
            catch (Microsoft.Data.Sqlite.SqliteException exception) when (exception.SqliteErrorCode == 19 && store.Activities(operational, "", 100).Any(entry => entry.Id == summary.Id)) { }
        }
        if (grant.WriteProject) new MemoryNativeCapture(store).RecordCompletion(grant, summary);
        session.MemoryCaptureError = "";
    }

    private static string Bound(string value, int maximum)
    {
        var safe = Runtime.Redactor.Redact(value);
        return safe.Length > maximum ? safe[..maximum] : safe;
    }
}
