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
                Kit.EmptyState(Icons.Graph, "No model contributions yet", "Model contributions appear once a call has been recorded. Some providers do not report tokens or cost."));
        var panel = Kit.Column(12, Kit.Text(title, "subtitle"));
        // One line that answers the question the section exists for: what was reported in total, and what was not. A zero
        // the provider actually reported reads as a zero; a figure nobody reported says so and is never counted as one.
        var withTokens = snapshot.Models.Where(row => row.ReportedTokens is not null).ToArray();
        var withCost = snapshot.Models.Where(row => row.Usage?.CostUsd is not null).ToArray();
        var missingTokens = snapshot.Models.Count - withTokens.Length;
        var missingCost = snapshot.Models.Count - withCost.Length;
        panel.Children.Add(Kit.Text(string.Join(" · ", new[]
        {
            withTokens.Length == 0 ? "Total reported tokens: Not reported by provider"
                : "Total reported tokens: " + ProviderUsage.Number(withTokens.Sum(row => row.ReportedTokens!.Value))
                  + (missingTokens > 0 ? $" ({missingTokens} of {snapshot.Models.Count} did not report)" : ""),
            withCost.Length == 0 ? "Cost: unavailable"
                : "$" + withCost.Sum(row => row.Usage!.CostUsd!.Value).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) + " reported"
                  + (missingCost > 0 ? $" ({missingCost} of {snapshot.Models.Count} did not report)" : ""),
        }), "small", "Text2Brush"));
        // The caveats are one disclosure, and it is here only when one of them is true of these numbers.
        var about = Kit.Column(6);
        if (snapshot.CompactHistory) about.Children.Add(Kit.Text("Compact project history. Open the original chat for file, test, role and evidence details.", "caption"));
        if (snapshot.OmittedModelEntries > 0) about.Children.Add(Kit.Text($"{snapshot.OmittedModelEntries:N0} model entries exceed the compact index budget; their counters are included under Additional retained models.", "caption"));
        if (snapshot.OmittedRuns > 0 || snapshot.OmittedEvents > 0) about.Children.Add(Kit.Text($"{snapshot.OmittedRuns:N0} earlier runs and {snapshot.OmittedEvents:N0} earlier events were omitted, so these figures are a lower bound.", "caption"));
        if (snapshot.SessionsWithoutAttribution > 0) about.Children.Add(Kit.Text($"{snapshot.SessionsWithoutAttribution:N0} retained sessions lack model attribution.", "caption"));
        about.Children.Add(Kit.Text("Durations add up time spent in calls, not the clock time of the task. Only the provider's own figures are shown; nothing is estimated.", "caption"));
        panel.Children.Add(new Expander { Header = "About these numbers", Content = about, HorizontalAlignment = HorizontalAlignment.Stretch });
        foreach (var row in snapshot.Models)
        {
            var model = row.AttributionOmitted ? "Identity in the original chat" : row.Model is "" or "Auto" ? "Model not reported (automatic selection)" : row.Model;
            // What the person came for: who, which model, what it used.
            var name = Kit.Text(row.Agent.Length > 0 ? row.Agent : "Agent not reported", "body");
            name.FontWeight = Avalonia.Media.FontWeight.SemiBold;
            var headline = Kit.Text(row.Provider.Length > 0 ? row.Provider + " · " + model : model, "small", "Text2Brush");
            var figures = Kit.Text(string.Join(" · ", new[] { row.ReportedTokens is { } reportedTokens ? ProviderUsage.Number(reportedTokens) + " tokens" : "Tokens not reported by provider", ProviderUsage.Cost(row.Usage), Duration(row) }
                .Where(part => part.Length > 0)), "small");
            // One quiet line, and only when the report is not the plain, confirmed one.
            var notes = new List<string>();
            if (row.Coverage != "Provider report") notes.Add(row.Coverage);
            if (!row.ModelReported && !row.AttributionOmitted) notes.Add("model not confirmed");
            if (row.Synthetic) notes.Add("synthetic evidence");
            var status = notes.Count > 0 ? Kit.Text(string.Join(" · ", notes), "caption", "Text3Brush") : null;
            var details = Kit.Column(8,
                Kit.Text($"Input {ProviderUsage.Number(row.Usage?.InputTokens)} · Output {ProviderUsage.Number(row.Usage?.OutputTokens)}", "small"),
                Kit.Text($"Cached input {ProviderUsage.Number(row.Usage?.CachedInputTokens)} · Reasoning {ProviderUsage.Number(row.Usage?.ReasoningTokens)}", "small"),
                Kit.Text($"{row.Invocations:N0} invocations · {row.UnreportedInvocations:N0} without token telemetry", "small"),
                Kit.Text($"{row.ToolCalls:N0} tool starts · {row.Errors:N0} errors · {row.Retries:N0} retries", "small"),
                Kit.Text($"{row.SkillSupplyRecords:N0} Skill supply records · {row.SkillsObserved:N0} provider/agent Skill activity reports", "caption"));
            if (!snapshot.CompactHistory)
            {
                Add(details, "Roles and what they did", row.Roles); Add(details, "Tasks", row.Tasks);
                Add(details, "Attributed file changes and source", row.Files); Add(details, "Test completion evidence", row.Tests);
                Add(details, "Skills supplied", row.SkillsSupplied); Add(details, "Outcomes and verification evidence", row.Outcomes);
                Add(details, "Evidence provenance", row.EvidenceSources);
            }
            if (row.WorkAttributionPartial && !row.AttributionOmitted) details.Children.Add(Kit.Text("The model changed during this call. Tokens are still counted per model; the shared evidence stays in Activity.", "caption"));
            var identity = string.Join('\n', row.Agent, row.AgentId, row.Provider, row.Model);
            var expander = new Expander { Header = "Inspect contribution", Content = details, HorizontalAlignment = HorizontalAlignment.Stretch,
                IsExpanded = expandedModels?.Contains(identity) == true };
            expander.PropertyChanged += (_, args) =>
            {
                if (args.Property != Expander.IsExpandedProperty || expandedModels is null) return;
                if (expander.IsExpanded) expandedModels.Add(identity); else expandedModels.Remove(identity);
            };
            Avalonia.Automation.AutomationProperties.SetName(expander, "Inspect contribution by " + row.Agent + " / " + model);
            panel.Children.Add(Kit.Column(6, name, headline, figures, status, expander, Kit.Divider()));
        }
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
            // The event carries the engine's own code for how the call ended (Ok, TimedOut, ...). That is not a word a
            // person reads, and printed raw it looks like the run's outcome spelled the same, so it goes through the one
            // word table every other outcome on this screen reads from.
            var state = end?.State.Length > 0 ? RunWords.Outcome(end.State) : end is not null ? RunOutcomeWords.Failed + " · completion error" : active ? SessionStatusText.Label(session.Status, reviewStatus: session.Outcome?.ReviewStatus ?? "") : RunOutcomeWords.Incomplete + " · completion not observed";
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
