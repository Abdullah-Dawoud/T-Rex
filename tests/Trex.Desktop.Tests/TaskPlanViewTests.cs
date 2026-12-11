using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TaskPlanViewTests
{
    private static string AllText(Control root) => string.Join("\n", root.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text));

    [AvaloniaFact]
    public void Plan_shows_overview_phases_status_reason_remedy_and_artifacts()
    {
        var session = new Session { Request = "Lion and rabbit 3D scene" };
        session.Tasks.AddRange([
            new TaskItem { Id = "task-0001", Title = "Plan the scene", Agent = "codex", State = TaskState.Done, Phase = "Scene planning", Verification = "Plan reviewed" },
            new TaskItem { Id = "task-0002", Title = "Generate script", Agent = "antigravity", State = TaskState.Blocked, Phase = "Scene generation", BlockKind = "permission",
                Error = "Antigravity blocked a command before it ran.", Remedy = "Allow commands in Antigravity.", ExpectedOutput = "scene.py" },
            new TaskItem { Id = "task-0003", Title = "Render", Agent = "antigravity", State = TaskState.Blocked, Phase = "Scene generation", BlockKind = "dependency",
                Dependencies = ["task-0002"], BlockedBy = ["task-0002"], Error = "Not run: #2 Generate script is blocked." },
            new TaskItem { Id = "task-0004", Title = "Export GLB", Agent = "codex", State = TaskState.Queued, Phase = "Scene generation", Dependencies = ["task-0003"] },
            new TaskItem { Id = "task-0005", Title = "Render", Agent = "codex", State = TaskState.Running, Phase = "Scene generation" },
            new TaskItem { Id = "task-0006", Title = "Check render", Agent = "codex", State = TaskState.Queued, Phase = "Scene generation", Dependencies = ["task-0005"] },
        ]);
        session.Artifacts.Add(new Artifact { Kind = ArtifactKind.File, Name = "scene.py", Path = @"C:\p\scene.py", TaskId = "task-0001" });
        var view = (Control)TaskPlanView.Build(PlanSnapshot.Build(session), id => id.ToUpperInvariant());
        var text = AllText(view);
        Assert.Contains("1 of 6 complete", text);
        Assert.Contains("16%", text);
        Assert.Contains("Phase 1 - Scene planning", text);
        Assert.Contains("Phase 2 - Scene generation", text);
        Assert.Contains("Why: Antigravity blocked a command before it ran.", text);
        Assert.Contains("What you can do: Allow commands in Antigravity.", text);
        Assert.Contains("Waiting", text);
        Assert.Contains("Blocked by earlier step", text);
        // Steps stay one line each: no small detail lines and no "What happens next" list.
        Assert.DoesNotContain("Expected output:", text);
        Assert.DoesNotContain("File: ", text);
        Assert.DoesNotContain("Depends on:", text);
        Assert.DoesNotContain("Agent: ", text);
        Assert.DoesNotContain("Not run: #2", text);
        Assert.DoesNotContain("What happens next", text);
    }
}
