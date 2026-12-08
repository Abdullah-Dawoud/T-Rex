using Trex.Core.Agents;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Trex.Desktop.Pages;

/// <summary>Readable reported usage, with operational evidence disclosed once per contributing model.</summary>
public static class UsageContributionView
{
    public static Control Build(UsageContributionSnapshot snapshot, string title = "Usage and contributions", ISet<string>? expandedModels = null)
    {
        if (snapshot.Models.Count == 0)
            return Kit.Column(16, Kit.Text(title, "subtitle"),
                snapshot.OmittedEvents > 0 || snapshot.OmittedRuns > 0 ? Kit.Text("Partial retained evidence. Earlier activity was omitted.", "caption", "WarningBrush") : null,
                Kit.EmptyState(Icons.Graph, "No model contributions yet", "Model contributions appear when an invocation is recorded. Some providers do not report tokens or cost."));
        var panel = Kit.Column(12, Kit.Text(title, "subtitle"),
            Kit.Text("Provider reports only. Unknown values stay unknown. Cached and reasoning tokens are not added again to totals.", "caption"));
        panel.Children.Add(Kit.Text($"{snapshot.Models.Sum(row => row.Invocations):N0} retained invocations · {snapshot.Models.Count:N0} contribution rows · {snapshot.Handoffs:N0} recovery checkpoints", "small"));
        if (snapshot.CompactHistory) panel.Children.Add(Kit.Text("Compact project history. Open the original chat for file, test, role and evidence details. Numeric counters retain their available precision.", "caption"));
        if (snapshot.OmittedModelEntries > 0) panel.Children.Add(Kit.Text($"{snapshot.OmittedModelEntries:N0} model entries exceed the compact index budget. Their counters remain included under Additional retained models; exact identity remains in each original session.", "caption"));
        if (snapshot.OmittedRuns > 0 || snapshot.OmittedEvents > 0)
            panel.Children.Add(Kit.Text($"Partial retained evidence: {snapshot.OmittedRuns:N0} earlier runs and {snapshot.OmittedEvents:N0} earlier events omitted. Contributions are a lower bound.", "caption", "WarningBrush"));
        if (snapshot.SessionsWithoutAttribution > 0)
            panel.Children.Add(Kit.Text($"{snapshot.SessionsWithoutAttribution:N0} retained session(s) lack model attribution. Legacy agent totals remain available in session diagnostics.", "caption"));
        foreach (var row in snapshot.Models)
        {
            var model = row.AttributionOmitted ? "Identity available in the original chat" : row.Model is "" or "Auto" ? "Model not reported (automatic selection)" : row.Model;
            var header = Kit.Column(4, Kit.Text(row.Agent.Length > 0 ? row.Agent : "Agent not reported", "body"),
                Kit.Text((row.Provider.Length > 0 ? row.Provider : "Provider not reported") + " · " + model, "small"),
                Kit.Text(row.AttributionOmitted ? "Combined retained counters; model attribution omitted from compact index" : row.ModelReported ? "Model identity reported by provider" : "Selected model; provider identity not confirmed", "caption"),
                Kit.Text(row.Coverage + (row.Synthetic ? " · Contains synthetic / demo evidence" : ""), "caption"));
            var values = Kit.Column(5,
                Kit.Text($"Input {ProviderUsage.Number(row.Usage?.InputTokens)} · Output {ProviderUsage.Number(row.Usage?.OutputTokens)}", "small"),
                Kit.Text($"Total reported tokens: {ProviderUsage.Number(row.ReportedTokens)} · {ProviderUsage.Cost(row.Usage)}", "small"),
                Kit.Text($"{row.Invocations:N0} invocations · {row.UnreportedInvocations:N0} without token telemetry · " + Duration(row), "caption"));
            var details = Kit.Column(8,
                Kit.Text($"Cached input: {ProviderUsage.Number(row.Usage?.CachedInputTokens)} · Reasoning: {ProviderUsage.Number(row.Usage?.ReasoningTokens)}", "small"),
                Kit.Text($"{row.ToolCalls:N0} tool-start records · {row.Errors:N0} errors · {row.Retries:N0} attributed retry events", "small"),
                Kit.Text($"{row.SkillSupplyRecords:N0} Skill supply records · {row.SkillsObserved:N0} provider/agent Skill activity reports. Supply does not prove use.", "caption"));
            if (!snapshot.CompactHistory)
            {
                Add(details, "Roles / operations", row.Roles); Add(details, "Tasks", row.Tasks);
                Add(details, "Attributed file changes and source", row.Files); Add(details, "Test completion evidence", row.Tests);
                Add(details, "Skills supplied", row.SkillsSupplied); Add(details, "Outcomes and verification evidence", row.Outcomes);
                Add(details, "Evidence provenance", row.EvidenceSources);
            }
            if (row.WorkAttributionPartial && !row.AttributionOmitted) details.Children.Add(Kit.Text("Provider routing changed within this gateway invocation. Tokens retain per-model attribution; shared operational evidence remains in Activity.", "caption"));
            var identity = string.Join('\n', row.Agent, row.AgentId, row.Provider, row.Model);
            var expander = new Expander { Header = "Inspect contribution", Content = details, HorizontalAlignment = HorizontalAlignment.Stretch,
                IsExpanded = expandedModels?.Contains(identity) == true };
            expander.PropertyChanged += (_, args) =>
            {
                if (args.Property != Expander.IsExpandedProperty || expandedModels is null) return;
                if (expander.IsExpanded) expandedModels.Add(identity); else expandedModels.Remove(identity);
            };
            Avalonia.Automation.AutomationProperties.SetName(expander, "Inspect contribution by " + row.Agent + " / " + model);
            panel.Children.Add(Kit.Column(8, header, values, expander, Kit.Divider()));
        }
        if (snapshot.Models.Count == 0)
            panel.Children.Add(Kit.EmptyState(Icons.Pulse, "No attributed invocations", "Model usage appears after an invocation starts. Native agents may report no tokens or cost."));
        panel.Children.Add(Kit.Text("Durations are summed invocation time, not wall-clock task time. File and test evidence requires explicit attribution; changes across a whole chat are not assigned by guesswork. Lists retain up to 40 distinct entries per model.", "caption"));
        return InlineDisclosure.OneAtATime(panel);
    }

    private static string Duration(ModelContribution row) => row.Seconds is { } seconds ? $"{TaskContributionProjection.Duration(seconds)} invocation time{(row.DurationPartial ? " (partial)" : "")}" : "Duration not reported";
    private static void Add(StackPanel panel, string title, string[] values)
    {
        if (values.Length == 0) return;
        panel.Children.Add(Kit.Column(3, Kit.Text(title, "caption"), Kit.Selectable(string.Join('\n', values), "small")));
    }
}

/// <summary>Only actual invocation start events create agent status. Configured providers are not running agents.</summary>
public static class AgentStatusView
{
    public static string ModelLabel(Session session, RuntimeEvent start)
    {
        RunRecord? record;
        lock (session) record = session.Runs.LastOrDefault(run => start.RunId.Length > 0 && run.RunId == start.RunId);
        var models = record?.AdapterCalls.Select(call => call.ReportedModel).Where(model => model.Length > 0).Distinct(StringComparer.Ordinal).ToArray() ?? [];
        if (models.Length == 0 && record?.ModelReported == true) models = [record.Model];
        return models.Length > 0 ? string.Join(" · ", models.Take(3)) + (models.Length > 3 ? $" +{models.Length - 3}" : "") + " (provider reported)"
            : start.Model is "" or "Auto" ? "Model not reported" : start.Model + " (selected; unconfirmed)";
    }

    public static Control Build(Session session, RuntimeEvent[] events, bool compact = false, ISet<string>? expandedAgents = null)
    {
        var panel = Kit.Column(10, Kit.Text(compact ? "Current agents" : "Agents and native sub-agents", "subtitle"));
        var starts = events.Where(item => item.Kind == RuntimeEventKind.AgentStarted).GroupBy(item => item.RunId.Length > 0 ? item.RunId : item.Id).Select(group => group.First()).TakeLast(30).ToArray();
        foreach (var start in starts.Reverse())
        {
            var observed = events.Where(item => start.RunId.Length > 0 && item.RunId == start.RunId).ToArray();
            var end = observed.LastOrDefault(item => item.Kind is RuntimeEventKind.AgentCompleted or RuntimeEventKind.Error && item.ParentId == start.RunId);
            var last = observed.LastOrDefault(item => item.Kind is RuntimeEventKind.ToolStarted or RuntimeEventKind.CommandStarted or RuntimeEventKind.Status or RuntimeEventKind.TestStarted) ?? start;
            var active = end is null && SessionStatusText.IsActive(session.Status);
            var modelLabel = ModelLabel(session, start);
            var state = end?.State.Length > 0 ? end.State : end is not null ? "Failed / completion error" : active ? SessionStatusText.Label(session.Status, reviewStatus: session.Outcome?.ReviewStatus ?? "") : "Completion not observed";
            var elapsed = end?.Seconds is { } reported ? TaskContributionProjection.Duration(reported) + " invocation time" : active ? TaskContributionProjection.Duration(Math.Max(0, (DateTimeOffset.UtcNow - start.At).TotalSeconds)) + " elapsed" : "Duration not reported";
            var content = Kit.Column(4, Kit.Text(start.Agent, "body"),
                Kit.Text((start.Provider.Length > 0 ? start.Provider : "Provider not reported") + " · " + modelLabel, "small"),
                Kit.Text(state + " · " + elapsed, "caption"), Kit.Text(last.Title, "small"));
            if (start.TaskId.Length > 0)
            {
                var task = session.Tasks.FirstOrDefault(item => item.Id == start.TaskId);
                content.Children.Add(Kit.Text("Task: " + (task?.Label ?? start.TaskId), "caption"));
            }
            var drill = Kit.Column(6, Kit.Text(start.Title, "small"));
            if (end?.Detail.Length > 0) drill.Children.Add(Kit.Text(end.Detail, "small"));
            var usage = observed.LastOrDefault(item => item.Kind == RuntimeEventKind.UsageUpdated && (item.ParentId.Length == 0 || item.ParentId == item.RunId));
            drill.Children.Add(Kit.Text(ProviderUsage.Describe(usage?.Usage), "small"));
            foreach (var child in observed.Where(item => item.Kind is RuntimeEventKind.SubAgentStarted or RuntimeEventKind.SubAgentCompleted).GroupBy(item => item.NativeId.Length > 0 ? item.NativeId : item.Agent))
                drill.Children.Add(Kit.Text("Native sub-agent: " + child.Last().Agent + " · " + child.Last().Title, "small"));
            if (!observed.Any(item => item.Kind is RuntimeEventKind.SubAgentStarted or RuntimeEventKind.SubAgentCompleted)) drill.Children.Add(Kit.Text("Sub-agent details not exposed by provider", "caption"));
            var identity = start.RunId.Length > 0 ? start.RunId : start.Id;
            var expander = new Expander { Header = "Agent breakdown", Content = drill, IsExpanded = expandedAgents?.Contains(identity) == true };
            expander.PropertyChanged += (_, args) =>
            {
                if (args.Property != Expander.IsExpandedProperty || expandedAgents is null) return;
                if (expander.IsExpanded) expandedAgents.Add(identity); else expandedAgents.Remove(identity);
            };
            content.Children.Add(expander);
            panel.Children.Add(Kit.Column(6, content, Kit.Divider()));
        }
        if (starts.Length == 0) panel.Children.Add(Kit.Text("No agent invocation observed. Configured providers are listed in Agents.", "small"));
        return InlineDisclosure.OneAtATime(panel);
    }
}
