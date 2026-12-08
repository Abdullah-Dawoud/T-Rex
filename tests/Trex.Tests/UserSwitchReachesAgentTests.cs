using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order items 11-13 (tests T6, T7, T64): a switch the user turned off (project writes, Run commands, an agent set to read-only) reaches the
/// launched CLI as that CLI's own read-only or no-shell setting, at every access level. With no switch off, every argument list is exactly
/// the one T-Rex built before (the normal path is unchanged, including ordinary calls that have no files to change).
/// </summary>
public sealed class UserSwitchReachesAgentTests
{
    public static TheoryData<NativeAccessLevel> Levels => new() { NativeAccessLevel.Standard, NativeAccessLevel.Extended, NativeAccessLevel.Full };

    private static AgentInvocation Call(NativeAccessLevel level, bool writesOff = false, bool commandsOff = false, bool allowWrites = true) => new()
    {
        Prompt = "x", WorkingDirectory = Path.GetTempPath(), AllowWrites = allowWrites, AllowCommands = !commandsOff, AllowNetwork = true,
        NativeAccess = level, WritesSwitchedOff = writesOff, CommandsSwitchedOff = commandsOff,
    };

    private static string After(List<string> args, string flag) => args[args.IndexOf(flag) + 1];

    private static List<string> AgyAllow(AgentInvocation invocation) =>
        JsonDocument.Parse(After(AntigravityAdapter.BuildArguments(invocation, "agy.log"), "--settings")).RootElement
            .GetProperty("permissions").GetProperty("allow").EnumerateArray().Select(item => item.GetString()!).ToList();

    // ---------------------------------------------------------------- writes switched off

    [Theory]
    [MemberData(nameof(Levels))]
    public void Codex_runs_in_its_read_only_sandbox_when_project_writes_are_switched_off(NativeAccessLevel level)
    {
        var args = CodexAdapter.BuildArguments(Call(level, writesOff: true), "last.txt");
        Assert.Equal("read-only", After(args, "--sandbox"));
        Assert.Single(args, arg => arg == "--sandbox");
        Assert.DoesNotContain("danger-full-access", args);
        // Only writes were switched off: the shell stays on, inside the read-only sandbox.
        Assert.DoesNotContain("features.shell_tool=false", args);
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public void Claude_uses_a_mode_that_does_not_approve_edits_when_project_writes_are_switched_off(NativeAccessLevel level)
    {
        var args = ClaudeCodeAdapter.BuildArguments(Call(level, writesOff: true));
        Assert.Equal("default", After(args, "--permission-mode"));
        Assert.DoesNotContain("bypassPermissions", args);
        Assert.DoesNotContain("acceptEdits", args);
        // Commands stay on, but only the shared read-only list is pre-approved, never "any command".
        Assert.NotEqual("Bash", After(args, "--allowedTools"));
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public void Antigravity_gets_no_file_tools_and_no_auto_mode_when_project_writes_are_switched_off(NativeAccessLevel level)
    {
        var invocation = Call(level, writesOff: true) with { AllowNativeWorkspaceAutonomy = true };
        Assert.DoesNotContain("--mode", AntigravityAdapter.BuildArguments(invocation, "agy.log"));
        var allow = AgyAllow(invocation);
        Assert.All(AntigravityAdapter.FileToolRules, rule => Assert.DoesNotContain(rule, allow));
        Assert.DoesNotContain("command(*)", allow);
        Assert.Contains("project writes off", AntigravityAdapter.CommandRule(invocation));
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public void Gemini_uses_its_default_mode_when_project_writes_are_switched_off(NativeAccessLevel level)
    {
        var args = GeminiCliAdapter.BuildArguments(Call(level, writesOff: true));
        Assert.Equal("default", After(args, "--approval-mode"));
    }

    // ---------------------------------------------------------------- commands switched off

    [Theory]
    [MemberData(nameof(Levels))]
    public void Codex_turns_its_shell_tool_off_when_run_commands_is_switched_off(NativeAccessLevel level)
    {
        var args = CodexAdapter.BuildArguments(Call(level, commandsOff: true), "last.txt");
        Assert.Contains("features.shell_tool=false", args);
        // Only commands were switched off: the sandbox the user's level asks for is unchanged.
        Assert.Equal(CodexAdapter.BuildArguments(Call(level), "last.txt").Where(arg => arg != "-c" && arg != "features.shell_tool=false"),
            args.Where(arg => arg != "-c" && arg != "features.shell_tool=false"));
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public void Claude_pre_approves_no_command_when_run_commands_is_switched_off(NativeAccessLevel level)
    {
        var args = ClaudeCodeAdapter.BuildArguments(Call(level, commandsOff: true));
        Assert.DoesNotContain("--allowedTools", args);
        Assert.DoesNotContain("bypassPermissions", args);
        Assert.Equal("acceptEdits", After(args, "--permission-mode"));
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public void Antigravity_gets_no_command_rule_when_run_commands_is_switched_off(NativeAccessLevel level)
    {
        var invocation = Call(level, commandsOff: true) with { AllowNativeWorkspaceAutonomy = true };
        Assert.DoesNotContain("--mode", AntigravityAdapter.BuildArguments(invocation, "agy.log"));
        var allow = AgyAllow(invocation);
        Assert.DoesNotContain(allow, rule => rule.StartsWith("command(", StringComparison.Ordinal));
        Assert.All(AntigravityAdapter.FileToolRules, rule => Assert.Contains(rule, allow));
        Assert.Contains("Run commands off", AntigravityAdapter.CommandRule(invocation));
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public void Gemini_never_runs_yolo_when_run_commands_is_switched_off(NativeAccessLevel level)
    {
        Assert.Equal("auto_edit", After(GeminiCliAdapter.BuildArguments(Call(level, commandsOff: true)), "--approval-mode"));
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public void Both_switches_off_combine(NativeAccessLevel level)
    {
        var call = Call(level, writesOff: true, commandsOff: true);
        var codex = CodexAdapter.BuildArguments(call, "last.txt");
        Assert.Equal("read-only", After(codex, "--sandbox"));
        Assert.Contains("features.shell_tool=false", codex);
        var claude = ClaudeCodeAdapter.BuildArguments(call);
        Assert.Equal("default", After(claude, "--permission-mode"));
        Assert.DoesNotContain("--allowedTools", claude);
        Assert.Equal("default", After(GeminiCliAdapter.BuildArguments(call), "--approval-mode"));
        Assert.DoesNotContain(AgyAllow(call), rule => rule.StartsWith("command(", StringComparison.Ordinal) || AntigravityAdapter.FileToolRules.Contains(rule));
        using var opencode = JsonDocument.Parse(OpenCodeAdapter.PermissionEnvironment(call)!);
        Assert.Equal("deny", opencode.RootElement.GetProperty("bash").GetProperty("*").GetString());
        Assert.Equal("deny", opencode.RootElement.GetProperty("edit").GetProperty("*").GetString());
    }

    [Fact]
    public void Opencode_is_started_with_its_own_shell_refusal_when_run_commands_is_switched_off()
    {
        // This test used to pin the advisory behaviour: "OpenCode's own permission.bash setting decides". That is exactly what the switch now
        // replaces. OpenCode takes no command-line allow list, so the rules are passed to OpenCode itself, merged after the user's and the
        // project's configuration.
        var invocation = Call(NativeAccessLevel.Standard, commandsOff: true);
        Assert.DoesNotContain("--auto", OpenCodeAdapter.BuildArguments(invocation));
        Assert.Contains("\"*\":\"deny\"", OpenCodeAdapter.PermissionEnvironment(invocation));
        var platform = Trex.Core.Platform.PlatformFactory.Create(Path.GetTempPath());
        var adapter = new OpenCodeAdapter(new Trex.Core.Runtime.ProcessRunner(platform), platform);
        Assert.Contains("refuse every shell command", AgentNativeCapabilities.PermissionRequest(adapter, invocation));
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public void Opencode_refuses_edits_when_project_writes_are_switched_off(NativeAccessLevel level)
    {
        // The switch is enforced by OpenCode's own permission rules, not by the plan agent: a call that may still write keeps its agent and
        // loses the edit tools. Before this change the switch reached OpenCode as nothing at all.
        var invocation = Call(level, writesOff: true);
        Assert.DoesNotContain("--agent", OpenCodeAdapter.BuildArguments(invocation));
        using var rules = JsonDocument.Parse(OpenCodeAdapter.PermissionEnvironment(invocation)!);
        Assert.Equal("deny", rules.RootElement.GetProperty("edit").GetProperty("*").GetString());
        // Only writes were switched off: the shell stays OpenCode's own business.
        Assert.False(rules.RootElement.TryGetProperty("bash", out _));
    }

    // ---------------------------------------------------------------- the normal path is unchanged

    [Theory]
    [MemberData(nameof(Levels))]
    public void Below_Full_Access_a_call_that_may_not_write_is_read_only_and_at_Full_Access_nothing_is_narrowed(NativeAccessLevel level)
    {
        foreach (var allowWrites in new[] { true, false })
        {
            var call = Call(level, allowWrites: allowWrites);
            // Least privilege below Full Access: a call that may not write is launched read-only, so its argument list differs from a write call
            // for that reason alone. Full Access narrows nothing, ever, because the user granted everything explicitly, so both lists are identical there.
            var readOnly = !allowWrites && level != NativeAccessLevel.Full;
            Assert.Equal(readOnly ? "read-only" : level == NativeAccessLevel.Full ? "danger-full-access" : "workspace-write", After(CodexAdapter.BuildArguments(call, "last.txt"), "--sandbox"));
            Assert.DoesNotContain("features.shell_tool=false", CodexAdapter.BuildArguments(call, "last.txt"));
            Assert.Equal(readOnly ? "default" : level == NativeAccessLevel.Full ? "bypassPermissions" : "acceptEdits", After(ClaudeCodeAdapter.BuildArguments(call), "--permission-mode"));
            Assert.Equal(readOnly ? "default" : level == NativeAccessLevel.Full ? "yolo" : "auto_edit", After(GeminiCliAdapter.BuildArguments(call), "--approval-mode"));
            // agy is narrowed for a call that may not write by its workspace mode being off, not by removing the file tool spellings: those go only
            // when the user switches project writes off.
            Assert.All(AntigravityAdapter.FileToolRules, rule => Assert.Contains(rule, AgyAllow(call)));
            Assert.Equal(level != NativeAccessLevel.Standard && !readOnly, AntigravityAdapter.BuildArguments(call, "agy.log").Contains("--mode"));
        }
    }

    [Fact]
    public void The_capability_gateway_keeps_both_switches_when_it_copies_an_invocation()
    {
        var copy = typeof(Trex.Core.Connections.AgentCapabilityGateway).GetMethod("Copy", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var copied = (AgentInvocation)copy.Invoke(null, [Call(NativeAccessLevel.Full, writesOff: true, commandsOff: true), "y", Array.Empty<McpServerSpec>()])!;
        Assert.True(copied.WritesSwitchedOff);
        Assert.True(copied.CommandsSwitchedOff);
    }

    // ---------------------------------------------------------------- the engine sets the switch only from the user's settings

    private const string Done = """{"goal_status":"COMPLETE","reason":"Done.","verification":"checked","tasks":[]}""";

    private static async Task<AgentInvocation> FirstCallAsync(Sandbox box, TeamMember leader, bool projectWrites = true, bool allowCommands = true)
    {
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Look at the project.", Leader = leader, Members = [leader],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), AskBeforeWrites = false,
            ProjectWritesAllowed = projectWrites, AllowCommands = allowCommands,
        }, new AgentRegistry(box.Platform, [leader.Adapter]), new ScriptedHost(), new SessionStore(box.Platform.Paths.Sessions));
        await engine.RunAsync(default);
        return ((FixtureAdapter)leader.Adapter).Invocations[0];
    }

    [Fact]
    public async Task A_read_only_project_reaches_the_agent_as_writes_switched_off()
    {
        using var box = new Sandbox("switch-project-read-only");
        var call = await FirstCallAsync(box, FixtureAdapter.Member(box.Platform, "lead", canWrite: true, run: _ => new() { Outcome = RunOutcome.Ok, Text = Done }), projectWrites: false);
        Assert.True(call.WritesSwitchedOff);
    }

    [Fact]
    public async Task A_call_that_may_not_write_says_so_once()
    {
        using var box = new Sandbox("pair-one-fact-each");
        var call = await FirstCallAsync(box, FixtureAdapter.Member(box.Platform, "lead", canWrite: true, run: _ => new() { Outcome = RunOutcome.Ok, Text = Done }));
        // Two facts, not one flag carrying both: this call may not write, and the user has switched nothing off.
        Assert.False(call.AllowWrites);
        Assert.False(call.WritesSwitchedOff);
    }

    [Fact]
    public async Task A_planning_call_with_nothing_to_change_is_not_narrowed()
    {
        using var box = new Sandbox("switch-normal-path");
        var call = await FirstCallAsync(box, FixtureAdapter.Member(box.Platform, "lead", canWrite: true, run: _ => new() { Outcome = RunOutcome.Ok, Text = Done }));
        Assert.False(call.AllowWrites);
        Assert.False(call.WritesSwitchedOff);
        Assert.False(call.CommandsSwitchedOff);
    }

    [Fact]
    public async Task An_agent_set_to_read_only_is_launched_read_only_and_the_other_agents_are_not()
    {
        using var box = new Sandbox("switch-agent-read-only");
        AgentRunResult Reply(AgentInvocation _) => new() { Outcome = RunOutcome.Ok, Text = Done };
        // "Can change files" off for an agent that can edit: the call carries the switch, so every editing adapter builds its read-only
        // argument list (see the adapter tests above).
        Assert.True((await FirstCallAsync(box, FixtureAdapter.Member(box.Platform, "reader", canWrite: false, run: Reply))).WritesSwitchedOff);
        // Every other agent is unaffected.
        Assert.False((await FirstCallAsync(box, FixtureAdapter.Member(box.Platform, "writer", canWrite: true, run: Reply))).WritesSwitchedOff);
        // An agent that cannot edit files at all has no switch to turn off and is never narrowed.
        Assert.False((await FirstCallAsync(box, FixtureAdapter.Member(box.Platform, "advisor", canWrite: false,
            capabilities: [Capability.ReadFiles, Capability.Planning], run: Reply))).WritesSwitchedOff);
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public void A_call_that_may_not_write_is_still_launched_read_only(NativeAccessLevel level)
    {
        // The two flags now say different things: nothing is switched off, and this call may not write. Every editing adapter
        // still launches it read-only, so a planning or review call can never change files the engine keeps no snapshot of.
        var call = Call(level, writesOff: false, allowWrites: false);
        if (level == NativeAccessLevel.Full)
        {
            // Full Access narrows nothing, ever: the user granted everything explicitly, so a call that may not write still runs at Full.
            Assert.Equal("danger-full-access", After(CodexAdapter.BuildArguments(call, "last.txt"), "--sandbox"));
            Assert.Equal("bypassPermissions", After(ClaudeCodeAdapter.BuildArguments(call), "--permission-mode"));
            Assert.Equal("yolo", After(GeminiCliAdapter.BuildArguments(call), "--approval-mode"));
            // OpenCode is the exception to "Full narrows nothing": its read-only agent is selected from the call's own write permission at every
            // level, because OpenCode has no separate permission flag that keeps a non-writing call out of the edit tools.
            Assert.Equal("plan", After(OpenCodeAdapter.BuildArguments(call), "--agent"));
            Assert.Contains(AgyAllow(call), rule => AntigravityAdapter.FileToolRules.Contains(rule));
            return;
        }
        Assert.Equal("read-only", After(CodexAdapter.BuildArguments(call, "last.txt"), "--sandbox"));
        Assert.Equal("default", After(ClaudeCodeAdapter.BuildArguments(call), "--permission-mode"));
        Assert.Equal("default", After(GeminiCliAdapter.BuildArguments(call), "--approval-mode"));
        Assert.Equal("plan", After(OpenCodeAdapter.BuildArguments(call), "--agent"));
        // agy keeps the file tool spellings and loses its workspace mode: the spellings are removed only by a switch the user turned off.
        Assert.DoesNotContain("--mode", AntigravityAdapter.BuildArguments(call, "agy.log"));
    }

    [Theory]
    [MemberData(nameof(Levels))]
    public void Every_editing_adapter_refuses_edits_for_an_agent_set_to_read_only(NativeAccessLevel level)
    {
        // RequestEngine gives a read-only agent AllowWrites=false and WritesSwitchedOff=true.
        var call = Call(level, writesOff: true, allowWrites: false);
        Assert.Equal("read-only", After(CodexAdapter.BuildArguments(call, "last.txt"), "--sandbox"));
        Assert.Equal("default", After(ClaudeCodeAdapter.BuildArguments(call), "--permission-mode"));
        Assert.Equal("default", After(GeminiCliAdapter.BuildArguments(call), "--approval-mode"));
        Assert.DoesNotContain(AgyAllow(call), rule => AntigravityAdapter.FileToolRules.Contains(rule));
        Assert.Equal("plan", After(OpenCodeAdapter.BuildArguments(call), "--agent"));
    }

    [Fact]
    public async Task Run_commands_off_reaches_the_agent_as_commands_switched_off()
    {
        using var box = new Sandbox("switch-commands-off");
        var call = await FirstCallAsync(box, FixtureAdapter.Member(box.Platform, "lead", canWrite: true, run: _ => new() { Outcome = RunOutcome.Ok, Text = Done }), allowCommands: false);
        Assert.True(call.CommandsSwitchedOff);
        Assert.False(call.WritesSwitchedOff);
    }
}
