using Trex.Core.Agents;

namespace Trex.Tests;

// Work order item 125: every Hermes tool_use emitted ToolStarted and nothing ever emitted the matching completion.
public sealed class HermesToolCompletionTests
{
    [Fact]
    public void Each_started_tool_gets_a_matching_completion()
    {
        var activities = new List<AgentActivity>();
        var tools = new HermesAdapter.HermesToolTracker(activities.Add);

        tools.Started("read_file");
        tools.Continued();               // Hermes went on with text: the tool is finished
        tools.Started("web_search");
        tools.Started("terminal");
        tools.Ended();                   // the run stopped before Hermes reported anything else

        var started = activities.Where(item => item.Kind == ActivityKind.ToolStarted).ToList();
        var finished = activities.Where(item => item.Kind == ActivityKind.ToolFinished).ToList();
        Assert.Equal(3, started.Count);
        Assert.Equal(started.Select(item => item.Id).Order(), finished.Select(item => item.Id).Order());
        Assert.Equal(3, started.Select(item => item.Id).Distinct().Count());
        Assert.Equal("Completed", finished.Single(item => item.Text == "read_file").State);
        Assert.All(finished.Where(item => item.Text != "read_file"), item => Assert.Equal("Ended", item.State));
        tools.Ended();
        Assert.Equal(6, activities.Count); // nothing is finished twice
    }
}
