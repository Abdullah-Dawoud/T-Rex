namespace Trex.Core.Sessions;

public enum PlanStatus { Pending, Waiting, Running, AwaitingVerification, Completed, Failed, Blocked, Cancelled, Skipped }

public sealed record PlanTaskView(TaskItem Task, PlanStatus Status, string Detail, IReadOnlyList<string> WaitingOn, IReadOnlyList<string> Artifacts);

public sealed record PlanPhaseView(string Name, IReadOnlyList<PlanTaskView> Tasks);

/// <summary>
/// Read-only view of the session's real task list. Every number is counted from task states;
/// nothing here is stored, so the plan can never drift from what actually ran.
/// </summary>
public sealed record PlanSnapshot(string Objective, int Total, int Completed, int Running, int Verifying, int Pending, int Failed, int Blocked,
    int Cancelled, int Skipped, int Percent, IReadOnlyList<PlanPhaseView> Phases, IReadOnlyList<string> Next)
{
    public bool Unfinished => Completed < Total;

    public static PlanSnapshot Build(Session session)
    {
        lock (session) return Build(session.Request, session.Tasks.ToList(), session.Artifacts.ToList());
    }

    public static PlanSnapshot Build(string objective, IReadOnlyList<TaskItem> tasks, IReadOnlyList<Artifact> artifacts)
    {
        var byId = tasks.ToDictionary(task => task.Id, StringComparer.OrdinalIgnoreCase);
        var views = new List<PlanTaskView>();
        foreach (var task in tasks)
        {
            var waitingOn = task.State == TaskState.Queued
                ? task.Dependencies.Where(id => byId.TryGetValue(id, out var prior) && prior.State != TaskState.Done).ToList() : [];
            var status = task.State switch
            {
                TaskState.Done => PlanStatus.Completed,
                TaskState.Starting or TaskState.Running => PlanStatus.Running,
                TaskState.Verifying => PlanStatus.AwaitingVerification,
                TaskState.Failed or TaskState.RepairRequired => PlanStatus.Failed,
                TaskState.Blocked => PlanStatus.Blocked,
                TaskState.Cancelled => PlanStatus.Cancelled,
                TaskState.Skipped => PlanStatus.Skipped,
                TaskState.Waiting => PlanStatus.Waiting,
                // A queued task behind a prerequisite that already stopped cannot start; say so instead of "Waiting".
                _ when waitingOn.Any(id => byId[id].State is TaskState.Failed or TaskState.Blocked or TaskState.Cancelled or TaskState.Skipped or TaskState.RepairRequired)
                    && !tasks.Any(repair => repair.RepairFor.Intersect(waitingOn).Any() && repair.State is TaskState.Queued or TaskState.Starting or TaskState.Running or TaskState.Verifying) => PlanStatus.Blocked,
                _ => waitingOn.Count > 0 ? PlanStatus.Waiting : PlanStatus.Pending,
            };
            var detail = status switch
            {
                PlanStatus.Blocked when task.State == TaskState.Queued => "Will not start: " + string.Join(", ", waitingOn.Select(id => byId[id].Label + " (" + byId[id].State + ")"))
                    + ". Fix or rerun it, then continue.",
                PlanStatus.Failed or PlanStatus.Blocked or PlanStatus.Cancelled or PlanStatus.Skipped =>
                    string.Join(" ", new[] { task.Error, task.Remedy }.Where(text => text.Length > 0)),
                PlanStatus.Waiting when waitingOn.Count > 0 => "Waiting for " + string.Join(", ", waitingOn.Select(id => byId[id].Label + " (" + byId[id].State + ")")),
                PlanStatus.Completed => task.Verification,
                PlanStatus.AwaitingVerification => "Checking the task's output and files before it counts as done.",
                _ => "",
            };
            var files = artifacts.Where(item => item.Kind == ArtifactKind.File && item.TaskId == task.Id).Select(item => item.Path).Distinct().ToList();
            views.Add(new(task, status, detail, waitingOn, files));
        }
        // Optional reviews the user did not ask for are not required work, so they do not count against progress.
        var counted = views.Where(view => !(view.Task.OptionalReview && view.Status == PlanStatus.Skipped)).ToList();
        int Count(PlanStatus status) => counted.Count(view => view.Status == status);
        var total = counted.Count;
        var completed = Count(PlanStatus.Completed);
        var phases = views.GroupBy(view => view.Task.Phase.Length > 0 ? view.Task.Phase : "Tasks", StringComparer.OrdinalIgnoreCase)
            .Select(group => new PlanPhaseView(group.Key, group.ToList())).ToList();
        var next = new List<string>();
        foreach (var view in views.Where(view => view.Status is PlanStatus.Running or PlanStatus.AwaitingVerification)) next.Add("Running: " + view.Task.Label);
        foreach (var view in views.Where(view => view.Status is PlanStatus.Pending)) next.Add("Next: " + view.Task.Label);
        foreach (var view in views.Where(view => view.Status is PlanStatus.Failed or PlanStatus.Blocked && view.Task.BlockKind != "dependency"))
            next.Add("Needs you: " + view.Task.Label + (view.Task.Remedy.Length > 0 ? " - " + view.Task.Remedy : ""));
        return new(objective, total, completed, Count(PlanStatus.Running), Count(PlanStatus.AwaitingVerification), Count(PlanStatus.Pending) + Count(PlanStatus.Waiting),
            Count(PlanStatus.Failed), Count(PlanStatus.Blocked), Count(PlanStatus.Cancelled), Count(PlanStatus.Skipped),
            total == 0 ? 0 : completed * 100 / total, phases, next);
    }
}
