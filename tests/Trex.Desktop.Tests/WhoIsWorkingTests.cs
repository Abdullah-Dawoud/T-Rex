using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 236: the app computed who was working and the header never said it, so in team work the person could not
/// see who was running. The header's team line now names them, from the plan's own task states.
/// </summary>
public sealed class WhoIsWorkingTests
{
    [Fact]
    public void One_agent_working_is_named()
    {
        var session = new Session { Tasks = { new TaskItem { Id = "task-0001", Agent = "backend-dev", State = TaskState.Running } } };
        Assert.Equal("backend-dev is working", LiveActivityHeader.WorkingLine(session));
    }

    [Fact]
    public void Several_agents_working_are_named_once_each()
    {
        var session = new Session
        {
            Tasks =
            {
                new TaskItem { Id = "task-0001", Agent = "backend-dev", State = TaskState.Running },
                new TaskItem { Id = "task-0002", Agent = "backend-dev", State = TaskState.Verifying },
                new TaskItem { Id = "task-0003", Agent = "qa", State = TaskState.Running },
                new TaskItem { Id = "task-0004", Agent = "writer", State = TaskState.Queued },
            },
        };
        Assert.Equal("backend-dev, qa are working", LiveActivityHeader.WorkingLine(session));
    }

    [Fact]
    public void Nobody_working_says_nothing_and_display_names_are_used()
    {
        Assert.Equal("", LiveActivityHeader.WorkingLine(null));
        var idle = new Session { Tasks = { new TaskItem { Id = "task-0001", Agent = "backend-dev", State = TaskState.Done } } };
        Assert.Equal("", LiveActivityHeader.WorkingLine(idle));
        var named = new Session { Tasks = { new TaskItem { Id = "task-0001", Agent = "backend-dev", State = TaskState.Running } } };
        Assert.Equal("Backend Dev is working", LiveActivityHeader.WorkingLine(named, id => id == "backend-dev" ? "Backend Dev" : id));
    }
}
