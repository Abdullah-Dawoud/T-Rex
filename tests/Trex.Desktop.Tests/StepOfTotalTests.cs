using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 216: the header counted "12 steps", then "13", then "19", with no total, so it read like progress and told
/// nobody anything. When a plan exists the count says where the run is in it; when there is no plan there is no number.
/// </summary>
public sealed class StepOfTotalTests
{
    private static TaskItem Task(string id, TaskState state) => new() { Id = id, Agent = "backend-dev", State = state };

    [Fact]
    public void A_plan_says_which_step_the_run_is_on()
    {
        var session = new Session
        {
            Tasks = { Task("task-0001", TaskState.Done), Task("task-0002", TaskState.Done), Task("task-0003", TaskState.Running), Task("task-0004", TaskState.Queued), Task("task-0005", TaskState.Queued) },
        };
        Assert.Equal("step 3 of 5", LiveActivityHeader.PlanProgress(session));
    }

    [Fact]
    public void A_finished_plan_does_not_run_past_its_total()
    {
        var session = new Session { Tasks = { Task("task-0001", TaskState.Done), Task("task-0002", TaskState.Done) } };
        Assert.Equal("step 2 of 2", LiveActivityHeader.PlanProgress(session));
    }

    [Fact]
    public void With_no_plan_there_is_no_number_at_all()
    {
        Assert.Equal("", LiveActivityHeader.PlanProgress(null));
        Assert.Equal("", LiveActivityHeader.PlanProgress(new Session()));
    }

    [Fact]
    public void The_header_shows_the_plan_position_while_working()
    {
        var header = Read("Pages", "LiveActivityHeader.cs");
        Assert.Contains("_counter.Text = working ? planProgress :", header);
        Assert.Contains("PlanProgress(session)", header);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
