using Trex.Core.Memory;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

public sealed partial class MemoryPage
{
    private IReadOnlyList<Trex.Core.Connections.GraphifySymbol> SearchProjectGraph(string root, string query)
    {
        if (root.Length == 0 || query.Length == 0 || Workspace.Core.Skills.SafeMode || !Workspace.Settings.Permissions.ReadFiles) return [];
        try
        {
            if (!Workspace.Core.SettingsStore.LoadProject(root).GraphifyEnabled) return [];
            return Workspace.Core.Graphify.FindCode(root, query, 12);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or ArgumentException or System.Text.Json.JsonException or KeyNotFoundException) { return []; }
    }

    private void RenderProjectKnowledge(IReadOnlyList<MemoryHit> hits, IReadOnlyList<AgentLedgerEntry> activities,
        IReadOnlyList<MemoryConflict> conflicts, IReadOnlyDictionary<string, string> sourceStates)
    {
        var now = DateTimeOffset.UtcNow;
        var records = hits.Where(hit => hit.Record.Status is MemoryStatus.Current or MemoryStatus.NeedsVerification or MemoryStatus.Temporary
            && (hit.Record.ExpiresAt is null || hit.Record.ExpiresAt > now))
            .OrderByDescending(hit => hit.Record.Tags.Contains("pinned")).ToArray();
        bool Imported(MemoryRecord record) => record.Source.Type is "import" or "snapshot" || record.Source.Reference.StartsWith("snapshot:", StringComparison.Ordinal);
        bool Verified(MemoryRecord record) => !Imported(record) && record.Status == MemoryStatus.Current && record.LastVerifiedAt is not null
            && (!sourceStates.TryGetValue(record.Id, out var state) || state is not ("source-changed" or "source-unavailable"));
        void Section(string title, IEnumerable<MemoryHit> entries, string empty)
        {
            _list.Children.Add(Kit.Text(title, "subtitle"));
            var selected = entries.Take(6).ToArray();
            foreach (var hit in selected) _list.Children.Add(ProjectRecord(hit, sourceStates.GetValueOrDefault(hit.Record.Id) ?? hit.Record.Status.ToString()));
            if (selected.Length == 0) _list.Children.Add(Kit.Text(empty, "caption"));
        }

        _list.Children.Add(Kit.Text("Project overview", "subtitle"));
        var overview = Kit.Text($"{SelectedProject?.Name} · {records.Length} saved · {activities.Count} earlier work entries", "small");
        ToolTip.SetTip(overview, "This view looks at up to 100 saved items and shows 6 per section. Search narrows it down.");
        _list.Children.Add(overview);
        _list.Children.Add(Kit.Text("Current source and tests win over anything saved here. Verified means the source still matches, or you confirmed it yourself; imported notes and earlier agent work still need a look.", "caption"));
        foreach (var hit in records.Where(hit => hit.Record.Kind == MemoryKind.Architecture && !Imported(hit.Record)).Take(2))
            _list.Children.Add(ProjectRecord(hit, sourceStates.GetValueOrDefault(hit.Record.Id) ?? hit.Record.Status.ToString()));
        Section("Decisions", records.Where(hit => hit.Record.Kind == MemoryKind.Decision && !Imported(hit.Record)), "No saved decisions in this view. Add a memory of type Decision.");
        Section("Verified facts and conventions", records.Where(hit => Verified(hit.Record) && hit.Record.Kind != MemoryKind.TaskState), "No verified facts in this view. Select a record to inspect its source and verify it.");
        Section("Current and open work", records.Where(hit => hit.Record.Kind == MemoryKind.TaskState), "No saved open task statements in this view. The open chat owns live task state.");
        foreach (var activity in activities.Where(entry => entry.Remaining.Length > 0).Take(3))
            _list.Children.Add(Kit.Text(activity.Agent + " · reported remaining: " + string.Join("; ", activity.Remaining.Take(3)), "small"));

        _list.Children.Add(Kit.Text("Handoffs and prior agent work", "subtitle"));
        _list.Children.Add(Kit.Text("Another agent can pick this work up later. That does not prove it was used, or that the decision still stands.", "caption"));
        foreach (var activity in activities.Take(6))
        {
            var chat = activity.SessionId.Length > 0 ? Workspace.Core.Sessions.Load(activity.SessionId)?.Title ?? "" : "";
            _list.Children.Add(Kit.Card(Kit.Column(5,
                Kit.Text(activity.Agent + " · " + activity.Task, "small"),
                Kit.Text(string.Join(" · ", new[] { chat.Length > 0 ? "Chat: " + chat : "", activity.StartedAt.ToLocalTime().ToString("g"),
                    activity.Completed ? "recorded as completed" : "completion not established" }.Where(part => part.Length > 0)), "caption"),
                Kit.Text(activity.Result[..Math.Min(activity.Result.Length, 500)], "small"),
                Kit.Button("Inspect work evidence · " + activity.Agent, () => InspectActivity(activity), "subtle"))));
        }
        if (activities.Count == 0) _list.Children.Add(Kit.Text("No prior agent activity matched this project and search.", "caption"));
        RenderSuppliedContext();

        Section("Source references", records.Where(hit => hit.Record.Source.Reference.Length > 0), "No source references in this view. Each saved record retains its source.");
        Section("Imported and unverified", records.Where(hit => !Verified(hit.Record)), "No imported or unverified active records in this view.");
        _list.Children.Add(Kit.Text("Attention and conflicts", "subtitle"));
        foreach (var hit in records.Where(hit => sourceStates.GetValueOrDefault(hit.Record.Id) is "source-changed" or "source-unavailable").Take(6))
            _list.Children.Add(ProjectRecord(hit, sourceStates[hit.Record.Id]));
        foreach (var conflict in conflicts.Take(4)) _list.Children.Add(ConflictCard(conflict, Inspect));
        if (conflicts.Count == 0 && !sourceStates.Values.Any(state => state is "source-changed" or "source-unavailable"))
            _list.Children.Add(Kit.Text("No changed sources or conflicting decisions turned up here. Imported items may still need a look.", "caption"));
        _list.Children.Add(Kit.Wrap(Kit.Button("Review candidates and conflicts", ShowProjectAttention, "subtle"),
            Kit.Button("Inspect imported history", () => _section.SelectedItem = "Sources", "subtle")));
    }

    /// <summary>
    /// One conflict, read as two records rather than two buttons. The record's own words sit above the button, long enough
    /// to recognise and marked where they are cut, and the button says what pressing it does instead of quoting the record.
    /// </summary>
    internal static Control ConflictCard(MemoryConflict conflict, Action<MemoryRecord, string> inspect) => Kit.Card(Kit.Column(5,
        Kit.Text("Potential conflict · requires review", "small"),
        Kit.Text(conflict.Reason, "caption"),
        Kit.Text("First record", "caption"),
        Kit.Selectable(Kit.Excerpt(conflict.A.Content, 240), "small"),
        Kit.Button("Inspect the first record", () => inspect(conflict.A, conflict.Reason), "subtle"),
        Kit.Text("Second record", "caption"),
        Kit.Selectable(Kit.Excerpt(conflict.B.Content, 240), "small"),
        Kit.Button("Inspect the second record", () => inspect(conflict.B, conflict.Reason), "subtle")));

    /// <summary>The card names what was saved, in the words the Add dialog offers, never the stored enum name.</summary>
    private static string KindText(MemoryKind kind) => kind switch
    {
        MemoryKind.Architecture => "Architecture",
        MemoryKind.Decision => "Decision",
        MemoryKind.BusinessRule => "Business rule",
        MemoryKind.Integration => "Integration",
        MemoryKind.BugLesson => "Lesson learned",
        MemoryKind.Terminology => "Term",
        MemoryKind.DeveloperPreference => "Preference",
        MemoryKind.Workflow => "Workflow",
        MemoryKind.TaskState => "Open work",
        MemoryKind.AgentActivity => "Agent work",
        MemoryKind.ReusablePattern => "Reusable pattern",
        _ => kind.ToString(),
    };

    private static string StateText(string state) => state switch
    {
        nameof(MemoryStatus.NeedsVerification) => "Needs verification",
        nameof(MemoryStatus.Current) => "Current",
        nameof(MemoryStatus.Superseded) => "Replaced",
        nameof(MemoryStatus.Historical) => "Old",
        nameof(MemoryStatus.Temporary) => "Temporary",
        nameof(MemoryStatus.Archived) => "Archived",
        "source-changed" => "Source changed",
        "source-unavailable" => "Source missing",
        _ => state,
    };

    /// <summary>Where an imported suggestion stands, in words. The stored state is unchanged.</summary>
    private static string CandidateStateText(string state) => state switch
    {
        "pending" => "Waiting for review",
        "accepted" => "Accepted",
        "rejected" => "Rejected",
        _ => state,
    };

    /// <summary>The opening of a record for its card, cut at a word and marked, so a label never reads as a whole statement.</summary>
    private static string Preview(string text, int limit = 150)
    {
        var flat = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (flat.Length <= limit) return flat;
        var cut = flat.LastIndexOf(' ', limit - 1);
        return (cut > limit / 2 ? flat[..cut] : flat[..limit]).TrimEnd(' ', ',', ';', ':', '.') + "\u2026";
    }

    private void ShowProjectAttention() => _section.SelectedItem = "Attention";

    private Control ProjectRecord(MemoryHit hit, string sourceState)
    {
        var item = hit.Record;
        var state = StateText(item.Status.ToString());
        if (sourceState != item.Status.ToString()) state += " · " + StateText(sourceState);
        return Kit.Card(Kit.Column(4,
            Kit.Text((item.Tags.Contains("pinned") ? "Pinned · " : "") + KindText(item.Kind) + " · " + state, "caption"),
            Kit.Button(Kit.Excerpt(item.Content, 150), () => Inspect(item, hit.Reason + "; source state " + sourceState), "subtle"),
            Kit.Text($"{MemoryFactsView.Origin(item)} · {MemoryFactsView.Stamp(item.UpdatedAt, withTime: true)}", "caption")));
    }

    private void InspectActivity(AgentLedgerEntry activity)
    {
        var panel = Kit.Column(7, Kit.Text("Prior agent work · reported evidence", "subtitle"),
            Kit.Selectable($"Agent: {activity.Agent}\nProvider: {activity.Provider}\nModel: {activity.Model}\nSession: {activity.SessionId}\nActivity: {activity.Id}\nTask: {activity.Task}", "small"),
            Kit.Selectable("Reported result: " + activity.Result, "small"));
        foreach (var (label, entries) in new[] { ("Inspected files", activity.FilesInspected), ("Changed files", activity.FilesChanged),
            ("Recorded test evidence", activity.Tests), ("Reported decisions", activity.Decisions), ("Failures", activity.Failures), ("Remaining", activity.Remaining), ("Memory IDs used", activity.MemoryIds) })
            if (entries.Length > 0) panel.Children.Add(Kit.Selectable(label + ":\n" + string.Join('\n', entries.Take(20)), "small"));
        panel.Children.Add(Kit.Text("Check the current files before you continue. An agent saying it finished is not proof that it did.", "caption"));
        _detail.Content = Kit.Card(panel);
    }

    private void RenderSuppliedContext()
    {
        var session = Workspace.Session;
        if (session is null || session.Projectless || SelectedProject is not { } project || !SessionStore.SamePath(session.Project, project.Path))
        { _list.Children.Add(Kit.Text("Open a chat in this project to inspect its selected and supplied context.", "caption")); return; }
        MemoryUse[] uses; MemoryToolUse[] tools;
        lock (session) { uses = session.MemoryUses.TakeLast(12).ToArray(); tools = session.MemoryToolUses.TakeLast(6).ToArray(); }
        var panel = Kit.Column(6, Kit.Text("This shows what was sent to the agent, not what it did with it. \"Supplied\" means the request went out; the source reference shows why it was picked.", "caption"));
        var chat = session.Title.Length > 0 ? "Chat: " + session.Title : "This chat";
        foreach (var use in uses)
        {
            var context = use.Context;
            panel.Children.Add(Kit.Button($"{use.Agent} · {use.Provider} · {(context.Submitted ? "Supplied to invocation" : "Selected; dispatch not recorded")} · {context.EstimatedTokens} estimated tokens", () =>
            {
                var detail = Kit.Column(6, Kit.Text("Recorded context · " + use.Agent, "subtitle"),
                    Kit.Text($"{chat} · task {use.Task} · destination {use.Provider} · {(context.Submitted ? "supplied to invocation" : "selection only")} · {context.Text.Length} characters", "caption"));
                foreach (var evidence in context.Evidence.Take(40))
                    detail.Children.Add(Kit.Text(string.Join(" · ", new[] { evidence.Category, evidence.State, evidence.Reason, evidence.Characters + " characters" }.Where(part => part.Length > 0)), "small"));
                if (context.Evidence.Count > 0)
                    detail.Children.Add(new Expander { Header = "Evidence identifiers", Content = Kit.Selectable(string.Join("\n\n", context.Evidence.Take(40).Select(evidence => $"{evidence.Category}: {evidence.Id}\nSource: {evidence.Source}")), "caption") });
                detail.Children.Add(new Expander { Header = "The exact context that was recorded", Content = Kit.Selectable(context.Text, "small") });
                _detail.Content = Kit.Card(detail);
            }, "subtle"));
        }
        foreach (var use in tools)
            panel.Children.Add(Kit.Button($"{use.Agent} · {use.Operation} · tool result · {MemoryFactsView.Stamp(use.At, withTime: true)}", () =>
                _detail.Content = Kit.Card(Kit.Column(6, Kit.Text("Observed memory tool result", "subtitle"),
                    Kit.Text($"{chat} · destination {use.Provider} · operation {use.Operation}", "caption"), Kit.Selectable(use.Text, "small"))), "subtle"));
        if (uses.Length == 0 && tools.Length == 0) panel.Children.Add(Kit.Text("No memory context or tool result recorded in the open chat.", "caption"));
        _list.Children.Add(new Expander { Header = "Context supplied in the open chat", Content = panel });
    }
}
