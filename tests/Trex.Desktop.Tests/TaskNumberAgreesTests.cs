using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// One task carried two numbers: the engine's sentences said "#1" from the task id, and the Execution Overview table
/// said "1" from the row's position in the plan. A task inserted or re-planned showed a different number from the
/// timeline beside it. Both now read one rule, and the table shows the task's own number.
/// </summary>
public sealed class TaskNumberAgreesTests
{
    [Theory]
    [InlineData("task-0001", "#1")]
    [InlineData("task-12", "#12")]
    [InlineData("abc-12", "abc-12")]
    [InlineData("task-0001-2", "task-0001-2")]
    [InlineData("no-digits", "no-digits")]
    public void The_rule_is_the_one_the_engine_always_used(string id, string expected) =>
        Assert.Equal(expected, TaskNumber.Of(id));

    [Fact]
    public void The_execution_table_shows_the_task_number_not_its_position()
    {
        // Plan order is task-0002 then task-0001, which is exactly the case the position-based column got wrong.
        var session = new Session
        {
            Tasks =
            {
                new TaskItem { Id = "task-0002", Title = "Second", Agent = "backend-dev", State = TaskState.Done },
                new TaskItem { Id = "task-0001", Title = "First", Agent = "backend-dev", State = TaskState.Done },
            },
        };
        var rows = HomePage.ExecutionRows(session);
        Assert.Equal("#2", rows[0].Number);
        Assert.Equal("#1", rows[1].Number);
    }

    [Fact]
    public void The_plan_and_the_engine_read_the_same_helper()
    {
        // The plan card shows one line per step and no step number since the one-line plan rows, so it has no number to disagree on.
        Assert.DoesNotContain("Task #", Read("Pages", "TaskPlanView.cs"));
        Assert.Contains("TaskNumber.Of(taskId)", Read("Orchestration", "RequestEngine.cs"));
        Assert.Contains("TaskNumber.Of(task.Id)", Read("Pages", "HomePage.Tables.cs"));
        Assert.DoesNotContain("(index + 1).ToString()", Read("Pages", "HomePage.Tables.cs"));
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var root = Path.Combine(directory.FullName, "src");
        return File.ReadAllText(Path.Combine(new[] { root, parts[0] == "Orchestration" ? "Trex.Core" : "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
