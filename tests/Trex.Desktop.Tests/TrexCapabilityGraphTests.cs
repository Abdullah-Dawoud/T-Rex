using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

// Synthetic operational fixtures; these tests do not invoke a provider.
public sealed class TrexCapabilityGraphTests
{
    private static (Session Session, RuntimeEvent[] Events) Fixture()
    {
        var session = new Session
        {
            Id = "caps",
            Tasks =
            [
                new() { Id = "render", Title = "Render the clip", Agent = "Engineer", Capabilities = ["video-skill"], CapabilityReason = "renders through a hosted API" },
                new() { Id = "mail", Title = "Email it", Agent = "Writer", Capabilities = ["gmail-mcp"], CapabilityReason = "sends mail" },
            ],
            SkillDelivery = [new() { Agent = "engineer", AgentName = "Engineer", Skill = "video-skill", SkillName = "Video Skill", Given = true }],
        };
        RuntimeEvent Event(string id, string agent, string task, RuntimeEventKind kind, string title = "", string command = "") =>
            new() { Id = id, SessionId = session.Id, Agent = agent, RunId = "run-" + agent, TaskId = task, Kind = kind, Title = title, Command = command, Source = RuntimeEventSource.Provider };
        var events = new[]
        {
            Event("s1", "Engineer", "render", RuntimeEventKind.AgentStarted),
            Event("k1", "Engineer", "render", RuntimeEventKind.SkillUsed, "Skill supplied: Video Skill"),
            Event("c1", "Engineer", "render", RuntimeEventKind.CommandStarted, command: "bash -lc 'ffmpeg -y -i in.mp4 out.mp4'"),
            Event("c2", "Engineer", "render", RuntimeEventKind.CommandStarted, command: "cd src"),
            Event("s2", "Writer", "mail", RuntimeEventKind.AgentStarted),
            Event("m1", "Writer", "mail", RuntimeEventKind.McpCall, "mcp__gmail__send_email: to me"),
        };
        return (session, events);
    }

    [Fact]
    public void Each_skill_tool_and_program_is_one_node_joined_to_the_agent_and_step_that_used_it()
    {
        var (session, events) = Fixture();
        var graph = AgentGraphProjection.Build(events, session);
        var capabilities = graph.Nodes.Where(node => node.Kind == AgentGraphNodeKind.Capability).ToArray();

        var skill = Assert.Single(capabilities, node => node.Activity == AgentGraphProjection.SkillCapability);
        Assert.Equal("Video Skill", skill.Title);
        Assert.Contains("renders through a hosted API", skill.Detail);
        var server = Assert.Single(capabilities, node => node.Activity == AgentGraphProjection.ToolCapability);
        Assert.Equal("gmail", server.Title);
        var program = Assert.Single(capabilities, node => node.Activity == AgentGraphProjection.ProgramCapability);
        Assert.Equal("ffmpeg", program.Title);
        // "cd" is a shell built-in, not a program.
        Assert.DoesNotContain(capabilities, node => node.Title == "cd");

        var engineer = Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Agent && node.Agent == "Engineer");
        var render = Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Task && node.Task == "render");
        Assert.Contains(graph.Edges, edge => edge.From == engineer.Key && edge.To == skill.Key && edge.Kind == "Given skill");
        Assert.Contains(graph.Edges, edge => edge.From == render.Key && edge.To == program.Key && edge.Kind == "Ran");
        Assert.Equal("Skills: Video Skill · Programs: ffmpeg", engineer.Uses);
        Assert.Contains("Skills: Video Skill", render.Uses);
    }

    [Fact]
    public void A_library_entry_the_planner_chose_is_shown_as_chosen_for_its_step()
    {
        var (session, events) = Fixture();
        var graph = AgentGraphProjection.Build(events, session);
        var mail = Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Task && node.Task == "mail");
        var chosen = Assert.Single(graph.Nodes, node => node.Kind == AgentGraphNodeKind.Capability && node.Title == "gmail-mcp");
        Assert.Equal(AgentGraphProjection.LibraryCapability, chosen.Activity);
        Assert.Contains(graph.Edges, edge => edge.From == mail.Key && edge.To == chosen.Key && edge.Kind == "Chosen for step");
        Assert.Contains("Library: gmail-mcp", mail.Uses);
        Assert.Contains("MCP: gmail", mail.Uses);
    }

    [Fact]
    public void Nexus_shows_skills_as_skill_symbols_and_servers_and_programs_as_tools_with_the_uses_line()
    {
        var (session, events) = Fixture();
        var nexus = NexusAdapter.Build(session, events, live: false, selected: "");
        Assert.Contains(nexus.Entities, entity => entity.Kind == NexusKind.Skill && entity.Label == "Skill · Video Skill");
        Assert.Contains(nexus.Entities, entity => entity.Kind == NexusKind.Tool && entity.Label == "MCP server · gmail");
        Assert.Contains(nexus.Entities, entity => entity.Kind == NexusKind.Tool && entity.Label == "Program · ffmpeg");
        Assert.Contains(nexus.Entities, entity => entity.Kind == NexusKind.Agent && entity.Uses.Contains("Programs: ffmpeg"));
    }

    [Theory]
    [InlineData("ffmpeg -i a.mp4 b.mp4", "ffmpeg")]
    [InlineData("powershell -NoProfile -Command \"magick in.png out.webp\"", "magick")]
    [InlineData("& 'C:\\Program Files\\Blender Foundation\\blender.exe' -b scene.blend", "blender")]
    [InlineData("cmd /c yt-dlp --version", "yt-dlp")]
    [InlineData("echo hi", "")]
    [InlineData("bash", "")]
    public void Program_names_look_through_shell_wrappers(string command, string expected) =>
        Assert.Equal(expected, AgentGraphProjection.ProgramName(command));
}
