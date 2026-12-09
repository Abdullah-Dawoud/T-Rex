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
                snapshot.OmittedEvents > 0 || snapshot.OmittedRuns > 0 ? Kit.Text("Some earlier activity is not shown.", "caption", "WarningBrush") : null,
                Kit.EmptyState(Icons.Graph, "No model usage yet", "Model usage appears after the first AI call. Some services do not report tokens or cost."));
        var panel = Kit.Column(12, Kit.Text(title, "subtitle"),
            Kit.Text("These are the numbers the AI service reported. What it did not report stays blank, and cached tokens are not counted twice.", "caption"));
        panel.Children.Add(Kit.Text($"{snapshot.Models.Sum(row => row.Invocations):N0} calls · {snapshot.Models.Count:N0} models · {snapshot.Handoffs:N0} recovery points", "small"));
        if (snapshot.CompactHistory) panel.Children.Add(Kit.Text("A shortened project history. Open the original chat for files, tests, roles and what proved them. Counts keep the precision they were recorded with.", "caption"));
        if (snapshot.OmittedModelEntries > 0) panel.Children.Add(Kit.Text($"{snapshot.OmittedModelEntries:N0} models are grouped together here. Their tokens are counted; open a chat to see which model it was.", "caption"));
        if (snapshot.OmittedRuns > 0 || snapshot.OmittedEvents > 0)
            panel.Children.Add(Kit.Text($"Some earlier activity is not shown: {snapshot.OmittedRuns:N0} earlier runs and {snapshot.OmittedEvents:N0} earlier events. So these totals are a minimum.", "caption", "WarningBrush"));
        if (snapshot.SessionsWithoutAttribution > 0)
            panel.Children.Add(Kit.Text($"{snapshot.SessionsWithoutAttribution:N0} older chats do not record which model ran them. Their tokens are counted but not listed by model.", "caption"));
        foreach (var row in snapshot.Models)
        {
            var model = row.AttributionOmitted ? "The model is named in the original chat" : row.Model is "" or "Auto" ? "Model not reported (chosen automatically)" : row.Model;
            var header = Kit.Column(4, Kit.Text(row.Agent.Length > 0 ? row.Agent : "Agent not reported", "body"),
                Kit.Text((row.Provider.Length > 0 ? row.Provider : "AI service not reported") + " · " + model, "small"),
                Kit.Text(row.AttributionOmitted ? "Counted together; the model was not recorded" : row.ModelReported ? "Model reported by the AI service" : "Model you chose; the service has not confirmed it", "caption"),
                Kit.Text(row.Coverage + (row.Synthetic ? " · Contains demo data" : ""), "caption"));
            var values = Kit.Column(5,
                Kit.Text($"Input {ProviderUsage.Number(row.Usage?.InputTokens)} · Output {ProviderUsage.Number(row.Usage?.OutputTokens)}", "small"),
                Kit.Text($"Total reported tokens: {ProviderUsage.Number(row.ReportedTokens)} · {ProviderUsage.Cost(row.Usage)}", "small"),
                Kit.Text($"{row.Invocations:N0} calls · {row.UnreportedInvocations:N0} with no token counts · " + Duration(row), "caption"));
            var details = Kit.Column(8,
                Kit.Text($"Cached input: {ProviderUsage.Number(row.Usage?.CachedInputTokens)} · Reasoning: {ProviderUsage.Number(row.Usage?.ReasoningTokens)}", "small"),
                Kit.Text($"{row.ToolCalls:N0} tool calls started · {row.Errors:N0} errors · {row.Retries:N0} retries", "small"),
                Kit.Text($"{row.SkillSupplyRecords:N0} skills offered · {row.SkillsObserved:N0} skill uses reported by the service or agent. Offering a skill does not prove it was used.", "caption"));
            if (!snapshot.CompactHistory)
            {
                Add(details, "Roles and what they did", row.Roles); Add(details, "Tasks", row.Tasks);
                Add(details, "Files changed, and where that was recorded", row.Files); Add(details, "Tests that finished", row.Tests);
                Add(details, "Skills supplied", row.SkillsSupplied); Add(details, "Results and checks", row.Outcomes);
                Add(details, "Where this came from", row.EvidenceSources);
            }
            if (row.WorkAttributionPartial && !row.AttributionOmitted) details.Children.Add(Kit.Text("The model changed during this call. Tokens are still counted for each model; what proved it is in Activity.", "caption"));
            var identity = string.Join('\n', row.Agent, row.AgentId, row.Provider, row.Model);
            var expander = new Expander { Header = "See this model's calls", Content = details, HorizontalAlignment = HorizontalAlignment.Stretch,
                IsExpanded = expandedModels?.Contains(identity) == true };
            expander.PropertyChanged += (_, args) =>
            {
                if (args.Property != Expander.IsExpandedProperty || expandedModels is null) return;
                if (expander.IsExpanded) expandedModels.Add(identity); else expandedModels.Remove(identity);
            };
            Avalonia.Automation.AutomationProperties.SetName(expander, "See the calls for " + row.Agent + " / " + model);
            panel.Children.Add(Kit.Column(8, header, values, expander, Kit.Divider()));
        }
        if (snapshot.Models.Count == 0)
            panel.Children.Add(Kit.EmptyState(Icons.Pulse, "No calls yet", "Usage appears once a call starts. Some agents report no tokens or cost."));
        panel.Children.Add(Kit.Text("Durations add up time spent in calls, not the clock time of the task. Files and tests are only counted for a model when the record says so; T-Rex never guesses. Each list keeps up to 40 entries per model.", "caption"));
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
            : start.Model is "" or "Auto" ? "Model not reported (automatic selection)" : start.Model + " (selected; unconfirmed)";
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
            var state = end?.State.Length > 0 ? end.State : end is not null ? RunOutcomeWords.Failed + " · completion error" : active ? SessionStatusText.Label(session.Status, reviewStatus: session.Outcome?.ReviewStatus ?? "") : RunOutcomeWords.Incomplete + " · completion not observed";
            var elapsed = end?.Seconds is { } reported ? TaskContributionProjection.Duration(reported) + " call time" : active ? TaskContributionProjection.Duration(Math.Max(0, (DateTimeOffset.UtcNow - start.At).TotalSeconds)) + " elapsed" : "Duration not reported";
            // One status line: the model's confidence folds into it instead of being a second caption.
            const string unconfirmedSuffix = " (selected; unconfirmed)";
            const string reportedSuffix = " (provider reported)";
            var modelUnconfirmed = modelLabel.EndsWith(unconfirmedSuffix, StringComparison.Ordinal);
            if (modelUnconfirmed) modelLabel = modelLabel[..^unconfirmedSuffix.Length];
            else if (modelLabel.EndsWith(reportedSuffix, StringComparison.Ordinal)) modelLabel = modelLabel[..^reportedSuffix.Length];
            var name = Kit.Text(start.Agent, "body");
            name.FontWeight = Avalonia.Media.FontWeight.SemiBold;
            var content = Kit.Column(4, name,
                Kit.Text((start.Provider.Length > 0 ? start.Provider : "Provider not reported") + " · " + modelLabel, "small", "Text2Brush"),
                Kit.Text(state + " · " + elapsed + (modelUnconfirmed ? " · model not confirmed" : ""), "caption", "Text3Brush"),
                Kit.Text(last.Title, "small"));
            if (start.TaskId.Length > 0)
            {
                // A task's own name, never its id: an id is bookkeeping, not something a person reads.
                var label = session.Tasks.FirstOrDefault(item => item.Id == start.TaskId)?.Label;
                if (!string.IsNullOrWhiteSpace(label)) content.Children.Add(Kit.Text("Task: " + label, "caption", "Text3Brush"));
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
        if (starts.Length == 0) panel.Children.Add(Kit.Text("No agent call was recorded. The providers you have set up are listed in Agents.", "small"));
        return InlineDisclosure.OneAtATime(panel);
    }
}
