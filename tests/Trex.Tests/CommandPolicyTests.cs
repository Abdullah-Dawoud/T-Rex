using System.Text.Json;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>H2: one shared command policy. Without Full Access agents get read-only commands plus what the user approved; T-Rex asks about the rest.</summary>
public sealed class CommandPolicyTests
{
    private static AgentInvocation Invocation(bool commands = true, bool any = false, IReadOnlyList<string>? approved = null, bool autonomy = false) => new()
    {
        Prompt = "x", WorkingDirectory = ".", AllowCommands = commands, AllowAnyCommand = any, ApprovedCommands = approved ?? [], AllowNativeWorkspaceAutonomy = autonomy,
    };

    private static List<string> AllowedTools(List<string> args)
    {
        var start = args.IndexOf("--allowedTools");
        return start < 0 ? [] : args.Skip(start + 1).TakeWhile(arg => !arg.StartsWith("--", StringComparison.Ordinal)).ToList();
    }

    [Fact]
    public void Claude_never_gets_bare_Bash_without_Full_Access()
    {
        var allowed = AllowedTools(ClaudeCodeAdapter.BuildArguments(Invocation()));
        Assert.DoesNotContain("Bash", allowed);
        Assert.Contains("Bash(git status:*)", allowed);
        Assert.Contains("Bash(git diff)", allowed);
        Assert.All(allowed, rule => Assert.StartsWith("Bash(", rule));
    }

    [Fact]
    public void Claude_gets_any_command_only_under_Full_Access_and_approved_commands_as_exact_rules()
    {
        Assert.Equal(["Bash"], AllowedTools(ClaudeCodeAdapter.BuildArguments(Invocation(any: true))));
        Assert.Contains("Bash(npm test)", AllowedTools(ClaudeCodeAdapter.BuildArguments(Invocation(approved: ["npm test"]))));
        // Commands off in T-Rex: the shared read-only list is still pre-approved, never any command, and nothing is denied.
        var off = ClaudeCodeAdapter.BuildArguments(Invocation(commands: false));
        Assert.DoesNotContain("Bash", AllowedTools(off));
        Assert.Contains("Bash(git status:*)", AllowedTools(off));
        Assert.DoesNotContain("--disallowedTools", off);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    public void Only_Full_Access_widens_commands_to_any_command(bool fullAccess, bool buildRunsCommands, bool any)
    {
        var access = ExecutionAccess.For(planWritesFiles: true, projectWritable: true, commandsAllowed: true, access: FullAccessPolicy.For(fullAccess), buildRunsCommands: buildRunsCommands, nativeWorkspaceMode: true);
        Assert.True(access.Commands);
        Assert.Equal(any, access.AnyCommand);
        Assert.False(ExecutionAccess.For(true, true, commandsAllowed: false, FullAccessPolicy.On, false, true).AnyCommand);
    }

    [Fact]
    public void Antigravity_rules_come_from_the_same_policy_and_open_only_under_Full_Access()
    {
        string Allow(AgentInvocation invocation) => string.Join(" ", JsonDocument.Parse(AntigravityAdapter.SettingsFor(invocation)).RootElement.GetProperty("permissions").GetProperty("allow").EnumerateArray().Select(rule => rule.GetString()));
        // Workspace mode granted by a build that runs commands, but no Full Access: no command(*).
        Assert.DoesNotContain("command(*)", Allow(Invocation(autonomy: true)));
        Assert.Contains("command(git status)", Allow(Invocation(autonomy: true)));
        Assert.Contains("command(npm test)", Allow(Invocation(autonomy: true, approved: ["npm test"])));
        Assert.Contains("command(*)", Allow(Invocation(autonomy: true, any: true)));
        // Work order item 123: checked on the live settings, not on the removed ReadOnlyCommands copy.
        foreach (var rule in CommandPolicy.ReadOnly) Assert.Contains($"command({rule.Command})", Allow(Invocation(autonomy: true)));
    }

    [Theory]
    [InlineData("git status --short", true)]
    [InlineData("git status && rm -rf x", false)]
    [InlineData("git diff --output=evil.txt", false)]
    [InlineData("git diff", true)]
    [InlineData("rm -rf /", false)]
    public void The_allowlist_matches_like_the_agents_do(string command, bool allowed) =>
        Assert.Equal(allowed, CommandPolicy.Allows(CommandPolicy.RulesFor(false, []), command));

    [Fact]
    public void A_denied_Claude_command_is_read_from_the_result_event()
    {
        using var document = JsonDocument.Parse("""{"type":"result","permission_denials":[{"tool_name":"Bash","tool_input":{"command":"npm test"}},{"tool_name":"Write","tool_input":{"file_path":"a"}}]}""");
        Assert.Equal(["npm test"], ClaudeCodeAdapter.DeniedCommands(document.RootElement).ToList());
    }

    [Fact]
    public async Task A_denied_command_is_shown_to_the_user_in_full_and_on_approval_the_call_runs_again_with_exactly_that_command()
    {
        using var sandbox = new Sandbox("command-ask");
        sandbox.LeaderPlans("""
            {"goal_status":"CONTINUE","reason":"Run tests.","tasks":[
              {"id":"a","title":"Run tests","objective":"Run npm test and report","executor":"Claude Code","dependencies":[],"affected_files":["a.txt"]}]}
            """, """{"goal_status":"COMPLETE","reason":"Done.","verification":"Checked.","tasks":[]}""");
        Environment.SetEnvironmentVariable("FAKE_CLAUDE_MODE", "deny-command");
        var core = sandbox.Core();
        core.Settings.Approvals.AskBeforeWrites = false;
        core.Settings.Leader = "claude-code";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var host = new ScriptedHost();
        var engine = core.CreateRequest(sandbox.Project, "Run the tests", host, core.BuildMembers(profile, agentIds: ["claude-code"]), profile, [], []);
        await engine.RunAsync(CancellationToken.None);

        var asked = Assert.Single(host.ApprovalList, request => request.Title == "Allow this command?");
        Assert.Equal("npm test", asked.Payload);
        Assert.Equal(ApprovalCategory.Irreversible, asked.Category);
        var executorRuns = File.ReadAllLines(sandbox.LogFile).Where(line => line.StartsWith("claude|executor|", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, executorRuns.Count);
        Assert.DoesNotContain("Bash(npm test)", executorRuns[0]);
        Assert.Contains("Bash(npm test)", executorRuns[1]);
        Assert.DoesNotContain(" Bash ", executorRuns[1] + " ");
    }

    [Fact]
    public async Task An_Antigravity_command_denial_becomes_a_question_and_the_retry_carries_an_exact_allow_rule_for_that_command()
    {
        using var box = new Sandbox("agy-command-ask");
        box.Mode("agy", "planning-denied");
        var core = box.Core();
        core.Settings.Leader = "antigravity";
        var profile = core.SettingsStore.LoadProject(box.Project);
        var host = new ScriptedHost();
        await core.CreateRequest(box.Project, "Build a workspace fixture", host, core.BuildMembers(profile, agentIds: ["antigravity"]), profile, [], []).RunAsync(default);

        Assert.Equal("Get-ChildItem -Recurse", Assert.Single(host.ApprovalList, request => request.Title == "Allow this command?").Payload);
        var runs = File.ReadAllLines(box.LogFile).Where(line => line.StartsWith("agy|", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, runs.Count);
        Assert.DoesNotContain("command(Get-ChildItem -Recurse)", runs[0]);
        Assert.Contains("command(Get-ChildItem -Recurse)", runs[1]);
        Assert.DoesNotContain("command(*)", runs[1]);
    }
}
