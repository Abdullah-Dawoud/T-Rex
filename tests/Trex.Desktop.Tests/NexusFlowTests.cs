using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class NexusFlowTests
{
    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void Light_leaves_the_thing_read_or_the_agent_writing_and_goes_out_when_the_work_ends()
    {
        var agent = new NexusEntity("agent", NexusKind.Agent, "Engineer", "Working", "test", Active: true);
        var task = new NexusEntity("task", NexusKind.Task, "Build", "Running", "test", Active: true);
        var read = new NexusEntity("read", NexusKind.Tool, "Read notes.md", "Running", "test", Active: true);
        var write = new NexusEntity("write", NexusKind.Tool, "Edit notes.md", "Running", "test", Active: true);
        var canvas = new NexusCanvas { Live = true };
        var none = new Dictionary<string, Avalonia.Rect>();
        canvas.Set(new([agent, task, read, write], [], ""), none, null);

        Assert.Equal("read", canvas.FlowFrom(agent, read));
        Assert.Equal("agent", canvas.FlowFrom(agent, write));
        // Work in progress is what glows, not the standing link between an agent and its task.
        Assert.Null(canvas.FlowFrom(agent, task));

        var finished = read with { Active = false, State = "Completed" };
        canvas.Set(new([agent, task, finished, write], [], ""), none, null);
        Assert.Null(canvas.FlowFrom(agent, finished));

        canvas.Live = false;
        Assert.Null(canvas.FlowFrom(agent, write));
    }
}
