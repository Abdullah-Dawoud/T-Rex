using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>Local models with tool support read and edit project files through tools that T-Rex runs.</summary>
public sealed class OllamaFileToolsTests
{
    private static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value);

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("/etc/hosts")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData(".env")]
    [InlineData(".git/config")]
    [InlineData("secrets/server.key")]
    public void Paths_outside_the_project_and_protected_files_are_refused(string path)
    {
        using var sandbox = new Sandbox("ollama-paths");
        var tools = new OllamaFileTools(sandbox.Project, canWrite: true);

        Assert.StartsWith("Error:", tools.Run("write_file", Args(new { path, content = "x" }), null));
        Assert.StartsWith("Error:", tools.Run("read_file", Args(new { path }), null));
        Assert.False(tools.Changed);
        Assert.False(File.Exists(Path.Combine(sandbox.Root, "outside.txt")));
    }

    [Fact]
    public void A_read_only_run_offers_and_accepts_no_writing_tool()
    {
        using var sandbox = new Sandbox("ollama-readonly");
        var tools = new OllamaFileTools(sandbox.Project, canWrite: false);

        Assert.Equal(2, tools.Definitions().Length);
        Assert.StartsWith("Error:", tools.Run("write_file", Args(new { path = "a.txt", content = "x" }), null));
        Assert.False(File.Exists(Path.Combine(sandbox.Project, "a.txt")));
    }

    [Fact]
    public void Editing_keeps_line_endings_and_never_replaces_a_file_that_was_not_read()
    {
        using var sandbox = new Sandbox("ollama-edit");
        var file = Path.Combine(sandbox.Project, "app.py");
        File.WriteAllText(file, "a = 1\r\nb = 1\r\n");
        var tools = new OllamaFileTools(sandbox.Project, canWrite: true);

        Assert.StartsWith("Error:", tools.Run("write_file", Args(new { path = "app.py", content = "gone" }), null));
        Assert.StartsWith("Error:", tools.Run("replace_text", Args(new { path = "app.py", old_text = " = 1", new_text = " = 2" }), null));
        Assert.Equal("Changed app.py.", tools.Run("replace_text", Args(new { path = "app.py", old_text = "a = 1\nb", new_text = "a = 2\nb" }), null));
        Assert.Equal("a = 2\r\nb = 1\r\n", File.ReadAllText(file));
        Assert.Equal("Saved new/folder/note.txt.", tools.Run("write_file", Args(new { path = "new/folder/note.txt", content = "hi" }), null));
        Assert.True(tools.Changed);
    }

    [Fact]
    public void A_tool_call_written_as_text_counts_only_for_a_listed_tool()
    {
        Assert.NotNull(OllamaAdapter.WrittenCall("```json\n{\"name\":\"write_file\",\"arguments\":{\"path\":\"a\",\"content\":\"b\"}}\n```"));
        Assert.Null(OllamaAdapter.WrittenCall("{\"name\":\"run_command\",\"arguments\":{}}"));
        Assert.Null(OllamaAdapter.WrittenCall("Use write_file to change the file."));
    }

    /// <summary>A tool-capable model that asks for one file and then reports it.</summary>
    private static LoopbackHttpServer FakeModel(string capabilities, List<string> chats) => new((path, request) =>
    {
        if (path == "/api/version") return "{\"version\":\"9.9.9\"}";
        if (path == "/api/tags") return "{\"models\":[{\"name\":\"tiny:1b\"}]}";
        if (path == "/api/show") return "{\"capabilities\":[" + capabilities + "]}";
        lock (chats) chats.Add(request);
        return request.Contains("\"role\":\"tool\"")
            ? "{\"message\":{\"role\":\"assistant\",\"content\":\"I created hello.txt.\"},\"done\":false}\n{\"done\":true,\"prompt_eval_count\":5,\"eval_count\":2}\n"
            : "{\"message\":{\"role\":\"assistant\",\"content\":\"\",\"tool_calls\":[{\"function\":{\"name\":\"write_file\",\"arguments\":{\"path\":\"hello.txt\",\"content\":\"hello\"}}}]},\"done\":false}\n"
              + "{\"done\":true,\"prompt_eval_count\":7,\"eval_count\":3}\n";
    });

    [Fact]
    public async Task A_local_only_team_changes_a_file_in_the_project()
    {
        using var sandbox = new Sandbox("ollama-build");
        var chats = new List<string>();
        using var server = FakeModel("\"completion\",\"tools\"", chats);
        Environment.SetEnvironmentVariable("OLLAMA_HOST", $"127.0.0.1:{server.Port}");
        Environment.SetEnvironmentVariable("TREX_OLLAMA_PATH", Sandbox.FakeAgentPath);
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["ollama"]);
        Assert.True(Assert.Single(members).CanWrite);

        var engine = core.CreateRequest(sandbox.Project, "Create a file named hello.txt containing hello", new ScriptedHost(), members, profile, [], []);
        var session = await engine.RunAsync(CancellationToken.None);

        Assert.True(session.Status == SessionStatus.Complete, session.Status + ": " + session.Outcome?.Reason);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(sandbox.Project, "hello.txt")));
        Assert.Contains("\"tools\"", chats[0]);
        Assert.Contains("\"num_ctx\":16384", chats[0]);
        Assert.Equal(12, session.Usage["ollama"].InputTokens);
    }

    [Fact]
    public async Task A_change_the_model_only_describes_is_not_reported_as_done()
    {
        using var sandbox = new Sandbox("ollama-claim");
        using var server = new LoopbackHttpServer((path, request) => path switch
        {
            "/api/version" => "{\"version\":\"9.9.9\"}",
            "/api/tags" => "{\"models\":[{\"name\":\"tiny:1b\"}]}",
            "/api/show" => "{\"capabilities\":[\"completion\",\"tools\"]}",
            _ => "{\"message\":{\"role\":\"assistant\",\"content\":\"I created hello.txt.\"},\"done\":false}\n{\"done\":true}\n",
        });
        Environment.SetEnvironmentVariable("OLLAMA_HOST", $"127.0.0.1:{server.Port}");
        Environment.SetEnvironmentVariable("TREX_OLLAMA_PATH", Sandbox.FakeAgentPath);
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var engine = core.CreateRequest(sandbox.Project, "Create a file named hello.txt containing hello", new ScriptedHost(),
            core.BuildMembers(profile, agentIds: ["ollama"]), profile, [], []);

        var session = await engine.RunAsync(CancellationToken.None);

        Assert.NotEqual(SessionStatus.Complete, session.Status);
        Assert.Contains("No file changed", session.Outcome!.Reason);
    }

    [Fact]
    public async Task A_model_without_tool_support_stays_text_only()
    {
        using var sandbox = new Sandbox("ollama-notools");
        var chats = new List<string>();
        using var server = FakeModel("\"completion\"", chats);
        Environment.SetEnvironmentVariable("OLLAMA_HOST", $"127.0.0.1:{server.Port}");

        var result = await new OllamaAdapter().RunAsync(
            new AgentDetection { Id = "ollama", Name = "Ollama", Path = "ollama", Status = AgentStatus.Supported },
            new AgentInvocation { Prompt = "hello", WorkingDirectory = sandbox.Project, AllowWrites = true }, CancellationToken.None);

        Assert.DoesNotContain("\"tools\"", chats.Single());
        Assert.False(File.Exists(Path.Combine(sandbox.Project, "hello.txt")));
        Assert.False(result.SideEffectsPossible);
    }

    [Fact]
    public void A_model_without_tool_support_is_named_as_the_reason_no_file_can_change()
    {
        var member = new TeamMember(new OllamaAdapter(), "deepseek-coder:6.7b", null, false, PrivacyKind.Local) { ModelUsesTools = false };

        var plan = CapabilityRouting.Plan(RequestClassifier.Classify("Create a file named hello.txt containing hello"), [member],
            new Trex.Core.Settings.PermissionSettings(), [], windows: true);

        var missing = Assert.Single(plan.Missing);
        Assert.Equal("This model cannot change files", missing.Title);
        Assert.Contains("deepseek-coder:6.7b", missing.Detail);
    }

    [Fact]
    public async Task A_selected_skill_reaches_the_local_model()
    {
        using var sandbox = new Sandbox("ollama-skill");
        var chats = new List<string>();
        using var server = FakeModel("\"completion\"", chats);
        Environment.SetEnvironmentVariable("OLLAMA_HOST", $"127.0.0.1:{server.Port}");

        await new OllamaAdapter(() => "tiny:1b").RunAsync(
            new AgentDetection { Id = "ollama", Name = "Ollama", Path = "ollama", Status = AgentStatus.Supported },
            new AgentInvocation { Prompt = "hello", WorkingDirectory = sandbox.Project,
                Skills = [new SkillContext("reuse", "reuse", "", sandbox.Root, "REUSE-EXISTING-CODE-FIRST")] }, CancellationToken.None);

        Assert.Contains("REUSE-EXISTING-CODE-FIRST", chats.Single());
        Assert.Contains("\"num_ctx\":16384", chats.Single());
    }

    [Fact]
    public void Only_the_installed_program_at_the_default_local_address_is_started()
    {
        using var sandbox = new Sandbox("ollama-start");
        var program = Path.Combine(sandbox.Root, OperatingSystem.IsWindows() ? "ollama.exe" : "ollama");
        File.WriteAllText(program, "");

        Assert.True(OllamaAdapter.MayStartServer(new Uri("http://127.0.0.1:11434/"), program));
        Assert.False(OllamaAdapter.MayStartServer(new Uri("http://127.0.0.1:1/"), program));
        Assert.False(OllamaAdapter.MayStartServer(new Uri("http://192.0.2.10:11434/"), program));
        Assert.False(OllamaAdapter.MayStartServer(new Uri("http://127.0.0.1:11434/"), "http://127.0.0.1:11434/"));
        Assert.False(OllamaAdapter.MayStartServer(new Uri("http://127.0.0.1:11434/"), Sandbox.FakeAgentPath));
    }

    [Theory]
    [InlineData(Trex.Core.Settings.RoutingPreset.Automatic)]
    [InlineData(Trex.Core.Settings.RoutingPreset.LowCost)]
    public void A_stronger_agent_still_leads_a_mixed_team(Trex.Core.Settings.RoutingPreset preset)
    {
        using var sandbox = new Sandbox("ollama-leader");
        var ollama = new TeamMember(new OllamaAdapter(), "tiny:1b", null, true, PrivacyKind.Local);
        var codex = new TeamMember(sandbox.Core().Registry.Get("codex")!, null, null, true, PrivacyKind.Cloud);

        var leader = new Router(new Trex.Core.Settings.TrexSettings()).ChooseLeader([ollama, codex], preset, "auto");

        Assert.Equal("codex", leader!.Id);
    }
}
