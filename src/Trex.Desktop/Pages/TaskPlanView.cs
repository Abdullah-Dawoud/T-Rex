using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia.Controls;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>
/// Task Plan and Progress: overview counts, then phases and tasks with status, owner, dependencies,
/// expected output and the real result or failure reason. It renders a <see cref="PlanSnapshot"/>,
/// which is computed from live task state, so it matches what the agents are doing.
/// </summary>
public static class TaskPlanView
{
    public static (string Text, Tone Tone) Look(PlanStatus status) => PlanStatusWords.Look(status);

    public static Control Build(PlanSnapshot plan, Func<string, string> agentName, Action? continueWork = null, Action? retryBlocked = null)
    {
        var root = Kit.Column(8);
        root.Children.Add(Kit.Row(8, Kit.Text("Plan and progress", "subtitle"), Kit.Text($"{plan.Completed} of {plan.Total} complete · {plan.Percent}%", "caption")));
        if (plan.Objective.Length > 0)
        {
            var objective = Kit.Selectable("Objective: " + Redactor.Redact(plan.Objective.Length > 240 ? plan.Objective[..240] + "..." : plan.Objective), "caption");
            objective.TextWrapping = TextWrapping.Wrap;
            root.Children.Add(objective);
        }
        root.Children.Add(new ProgressBar { Minimum = 0, Maximum = Math.Max(1, plan.Total), Value = plan.Completed, Height = 5 });
        // One count, said once: the line above already states "how many of how many complete". The badges carry only what
        // that line cannot - the steps that are somewhere else than done.
        var counts = Kit.Wrap(); counts.ItemSpacing = 6; counts.LineSpacing = 6;
        if (plan.Verifying > 0) counts.Children.Add(Kit.Badge($"{plan.Verifying} awaiting verification", Tone.Info));
        if (plan.Running > 0) counts.Children.Add(Kit.Badge($"{plan.Running} running", Tone.Accent));
        if (plan.Pending > 0) counts.Children.Add(Kit.Badge($"{plan.Pending} pending", Tone.Neutral));
        if (plan.Failed > 0) counts.Children.Add(Kit.Badge($"{plan.Failed} failed", Tone.Danger));
        if (plan.Blocked > 0) counts.Children.Add(Kit.Badge($"{plan.Blocked} blocked", Tone.Warning));
        if (plan.Cancelled + plan.Skipped > 0) counts.Children.Add(Kit.Badge($"{plan.Cancelled + plan.Skipped} cancelled or skipped", Tone.Neutral));
        root.Children.Add(counts);
        var actions = Kit.Wrap(); actions.ItemSpacing = 8;
        if (continueWork is not null) actions.Children.Add(Kit.Button("Continue unfinished work", continueWork, "primary"));
        if (retryBlocked is not null) actions.Children.Add(Kit.Button("Retry blocked step after changing permissions", retryBlocked, "subtle"));
        if (actions.Children.Count > 0) root.Children.Add(actions);
        var number = 0;
        for (var index = 0; index < plan.Phases.Count; index++)
        {
            var phase = plan.Phases[index];
            var name = System.Text.RegularExpressions.Regex.Replace(phase.Name, @"^\s*phase\s*\d+\s*[-:.–—]\s*", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            root.Children.Add(Kit.Text(plan.Phases.Count > 1 || phase.Name != "Tasks" ? $"Phase {index + 1} - {name}" : "Steps", "subtitle"));
            foreach (var view in phase.Tasks) root.Children.Add(TaskCard(view, ++number, agentName));
        }
        return root;
    }

    private static Control TaskCard(PlanTaskView view, int number, Func<string, string> agentName)
    {
        var task = view.Task;
        var (text, tone) = Look(view.Status);
        if ((task.BlockKind == "dependency" || task.State == TaskState.Queued) && view.Status == PlanStatus.Blocked) text = "Blocked by earlier step";
        var title = Kit.Selectable(task.Label, "small");
        title.TextWrapping = TextWrapping.Wrap;
        // One line per step: status, number and title. Only a step that stopped says why and what to do.
        var lines = new List<Control?> { Kit.Row(6, Kit.Badge(text, tone), Kit.Selectable($"{number}. ", "caption"), title) };
        void Line(string label, string value, string? foreground = null)
        {
            if (value.Length == 0) return;
            var block = Kit.Selectable(label + Redactor.Redact(value.Length > 600 ? value[..600] + "..." : value), "caption", foreground);
            block.TextWrapping = TextWrapping.Wrap;
            lines.Add(block);
        }
        if (view.Status is PlanStatus.Failed or PlanStatus.Blocked && task.BlockKind != "dependency")
        {
            Line("Why: ", task.Error, "DangerBrush");
            Line("What you can do: ", task.Remedy);
        }
        return Kit.Panel(Kit.Column(3, lines.ToArray()));
    }
}
