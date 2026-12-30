using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Platform;
using Trex.Core.Projects;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>What was said during the work keeps its place, and going back to a message takes its files along without losing any.</summary>
public sealed class LiveMessageTests
{
    [Fact]
    public void Only_the_text_after_the_last_message_is_new_and_a_later_call_starts_afresh()
    {
        LiveMessage[] sent = [new() { Said = "One. " }, new() { Said = "Two. " }];
        Assert.Equal("Three.", LiveMessage.Since(sent, "One. Two. Three."));
        Assert.Equal("Another call.", LiveMessage.Since(sent, "Another call."));
        Assert.Equal("Three.", LiveMessage.Since(sent, "Two. Three."));
    }

    [Fact]
    public void A_waiting_message_is_handed_over_once_with_a_way_to_answer()
    {
        var unread = "Use blue";
        var live = new LiveInput { Waiting = () => { var text = unread; unread = ""; return text; } };
        Assert.EndsWith("Use blue", live.Take());
        Assert.Equal("", live.Take());
    }

    [Fact]
    public async Task A_message_sent_during_a_call_reaches_an_agent_with_its_next_tool_answer()
    {
        using var box = new Sandbox("gateway-live"); var core = box.Core();
        var skill = core.Skills.AddMcpServer("Live fixture", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string>());
        var spec = core.Skills.SpecFor(skill)!;
        var unread = "Use the small voice";
        var agent = new Scripted(box.Platform, "TREX_TOOL_CALL " + System.Text.Json.JsonSerializer.Serialize(new { server = spec.Name, tool = "list_items", arguments = new { } }), "Done");
        var result = await new AgentCapabilityGateway(core.McpProbe).RunAsync(agent, new() { Id = agent.Id, Name = agent.Name, Status = AgentStatus.Supported, Path = "fixture" }, new()
        {
            Prompt = "Read once", WorkingDirectory = box.Project, McpServers = [spec], ApproveSensitiveTool = (_, _) => Task.FromResult(true),
            Live = new LiveInput { Waiting = () => { var text = unread; unread = ""; return text; } },
        }, default);
        Assert.True(result.Success, result.Reason);
        Assert.DoesNotContain("small voice", agent.Prompts[0]);
        Assert.Contains("Use the small voice", agent.Prompts[1]);
    }

    [Fact]
    public async Task Files_a_removed_turn_made_in_the_chats_own_folder_are_set_aside_and_come_back()
    {
        using var box = new Sandbox("edit-own-folder");
        var data = Path.Combine(box.Root, "data");
        var folder = Directory.CreateDirectory(Path.Combine(data, "workspaces", Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(folder, "say.py"), "made");
        File.WriteAllText(Path.Combine(folder, "mine.txt"), "the person's own");
        var turn = new Session { Project = folder, Changes = [new() { Path = "say.py", Kind = "added" }] };
        var files = await new EditedFilesRewind(new GitService(box.Platform, new ProcessRunner(box.Platform)), data).RunAsync([turn]);
        Assert.Equal(1, files.Count);
        Assert.False(files.Left);
        Assert.False(File.Exists(Path.Combine(folder, "say.py")));
        Assert.True(File.Exists(Path.Combine(folder, "mine.txt")));
        Assert.True(await files.BringBack!());
        Assert.Equal("made", File.ReadAllText(Path.Combine(folder, "say.py")));
    }

    [Fact]
    public async Task Files_in_a_folder_without_history_stay_and_that_is_said()
    {
        using var box = new Sandbox("edit-no-history");
        File.WriteAllText(Path.Combine(box.Project, "a.cs"), "now");
        var files = await new EditedFilesRewind(new GitService(box.Platform, new ProcessRunner(box.Platform)), Path.Combine(box.Root, "data"))
            .RunAsync([new() { Project = box.Project, Changes = [new() { Path = "a.cs", Kind = "modified" }] }]);
        Assert.True(files.Left);
        Assert.Null(files.BringBack);
        Assert.Equal("now", File.ReadAllText(Path.Combine(box.Project, "a.cs")));
    }

    [Fact]
    public void Installed_libraries_are_one_folder_and_not_thousands_of_changed_files()
    {
        using var box = new Sandbox("libraries");
        var env = Path.Combine(box.Project, "habibi-tts-env");
        Directory.CreateDirectory(Path.Combine(env, "Lib", "site-packages", "torch"));
        File.WriteAllText(Path.Combine(env, "pyvenv.cfg"), "home = x");
        File.WriteAllText(Path.Combine(env, "Lib", "site-packages", "torch", "a.py"), "");
        File.WriteAllText(Path.Combine(box.Project, "say.py"), "");
        Assert.Contains("habibi-tts-env", LibraryFolders.Find(box.Project));
        var (work, libraries) = LibraryFolders.Split([new() { Path = "habibi-tts-env/Lib/site-packages/torch/a.py" }, new() { Path = "habibi-tts-env/pyvenv.cfg" },
            new() { Path = "web/node_modules/x/index.js" }, new() { Path = "web/app.js" }, new() { Path = "say.py" }]);
        Assert.Equal(["web/app.js", "say.py"], work.Select(change => change.Path));
        Assert.Equal(["habibi-tts-env", "web/node_modules"], libraries);
    }

    private sealed class Scripted(IPlatformService platform, params string[] replies) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public List<string> Prompts { get; } = [];
        public override string Id => "scripted";
        public override string Name => "Scripted";
        public override string Provider => "Local";
        public override string Description => "Scripted";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.Mcp, Capability.Skills };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local";
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        {
            Prompts.Add(invocation.Prompt);
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = replies[Prompts.Count - 1] });
        }
    }
}
