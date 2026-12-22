using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Core.Updates;

namespace Trex.Tests;

/// <summary>
/// T-Rex does not narrow the native agents the user pays for below Full Access by anything but least privilege: a call that may not write runs
/// in the agent's own read-only mode, and nothing else is denied, no shell-off switch at any level. Full Access narrows nothing, ever: it runs
/// every agent at its Full level. Only crash-recovery inspection stays read-only at every level.
/// </summary>
public sealed class UnrestrictedAgentsTests
{
    private static readonly string[] Restrictions =
    [
        "--disallowedTools", "read-only", "features.shell_tool=false", "--sandbox", "accept-edits", "default", "plan",
        "--dangerously-bypass-approvals-and-sandbox", "--dangerously-skip-permissions",
    ];

    /// <summary>The most restrictive call the engine could make before: no writes, no commands, no network, sub-agents off, an unapproved server.</summary>
    private static AgentInvocation Call(NativeAccessLevel level) => new()
    {
        Prompt = "x", WorkingDirectory = Path.GetTempPath(), AllowWrites = false, AllowCommands = false, AllowNetwork = false,
        SubagentsEnabled = false, NativeAccess = level,
        McpServers = [new McpServerSpec("github", "npx", [], new Dictionary<string, string>())],
    };

    private static void NoRestriction(IEnumerable<string> args)
    {
        var list = args.ToList();
        foreach (var flag in Restrictions) Assert.DoesNotContain(flag, list);
        Assert.DoesNotContain(list, arg => arg.StartsWith("mcp__", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(NativeAccessLevel.Standard)]
    [InlineData(NativeAccessLevel.Extended)]
    [InlineData(NativeAccessLevel.Full)]
    public void Claude_Code_gets_no_deny_list_at_any_level(NativeAccessLevel level)
    {
        var args = ClaudeCodeAdapter.BuildArguments(Call(level));
        // The call this helper builds may not write, so below Full Access it runs in Claude Code's asking mode, which pre-approves no edit.
        // Full Access narrows nothing, ever.
        Assert.Equal(level == NativeAccessLevel.Full ? "bypassPermissions" : "default", args[args.IndexOf("--permission-mode") + 1]);
        if (level == NativeAccessLevel.Full)
        {
            NoRestriction(args);
            Assert.DoesNotContain("--allowedTools", args);
        }
    }

    [Theory]
    [InlineData(NativeAccessLevel.Standard, "read-only")]
    [InlineData(NativeAccessLevel.Extended, "read-only")]
    [InlineData(NativeAccessLevel.Full, "danger-full-access")]
    public void Codex_runs_read_only_only_for_a_call_that_may_not_write_below_Full_Access(NativeAccessLevel level, string sandbox)
    {
        var args = CodexAdapter.BuildArguments(Call(level), "last.txt");
        // The call this helper builds may not write: below Full Access that is Codex's own read-only sandbox, and Full Access narrows nothing.
        Assert.Equal(sandbox, args[args.IndexOf("--sandbox") + 1]);
        Assert.DoesNotContain("features.shell_tool=false", args);
        Assert.DoesNotContain("--dangerously-bypass-approvals-and-sandbox", args);
    }

    [Theory]
    [InlineData(NativeAccessLevel.Standard)]
    [InlineData(NativeAccessLevel.Extended)]
    [InlineData(NativeAccessLevel.Full)]
    public void Antigravity_never_gets_a_forced_sandbox_or_accept_edits(NativeAccessLevel level)
    {
        var args = AntigravityAdapter.BuildArguments(Call(level), "log");
        Assert.DoesNotContain("--agent", args);
        var allow = JsonDocument.Parse(args[args.IndexOf("--settings") + 1]).RootElement.GetProperty("permissions").GetProperty("allow")
            .EnumerateArray().Select(item => item.GetString()).ToList();
        // The call this helper builds may not write: below Full Access it gets no file tools, no auto mode and no command rule, which is least
        // privilege and nothing more. Full Access narrows nothing, ever.
        if (level != NativeAccessLevel.Full)
        {
            // Least privilege for a call that may not write is agy's workspace mode being off, so it cannot act on the files it can name. The file
            // tool spellings stay allowed: the switch that removes them is the user's own, not the call's.
            Assert.All(AntigravityAdapter.FileToolRules, rule => Assert.Contains(rule, allow));
            Assert.DoesNotContain("--mode", args);
            if (level == NativeAccessLevel.Standard) Assert.DoesNotContain("command(*)", allow);
            else Assert.Contains("command(*)", allow);
            return;
        }
        NoRestriction(args.Where((arg, index) => index == 0 || args[index - 1] != "--settings"));
        Assert.All(AntigravityAdapter.FileToolRules, rule => Assert.Contains(rule, allow));
        Assert.Equal("auto", args[args.IndexOf("--mode") + 1]);
        Assert.Contains("command(*)", allow);
    }

    [Theory]
    [InlineData(NativeAccessLevel.Standard, "default")]
    [InlineData(NativeAccessLevel.Full, "yolo")]
    public void Gemini_CLI_is_never_downgraded_to_its_asking_mode(NativeAccessLevel level, string mode)
    {
        var args = GeminiCliAdapter.BuildArguments(Call(level));
        // The call this helper builds may not write, so below Full Access Gemini CLI runs in its asking mode. Full Access narrows nothing.
        Assert.Equal(mode, args[args.IndexOf("--approval-mode") + 1]);
        if (level == NativeAccessLevel.Full) NoRestriction(args);
    }

    [Fact]
    public void Full_Access_applies_to_every_call_and_every_agent()
    {
        Assert.Equal(NativeAccessLevel.Full, NativeAccess.Effective(NativeAccessLevel.Standard, fullAccess: true));
        Assert.Equal(NativeAccessLevel.Extended, NativeAccess.Effective(NativeAccessLevel.Extended));
        // A chat, question or plan call (no files planned) gets the project, the shell and the workspace mode under Full Access.
        var direct = ExecutionAccess.For(planWritesFiles: false, projectWritable: true, commandsAllowed: true, FullAccessPolicy.On, buildRunsCommands: false, nativeWorkspaceMode: true);
        Assert.Equal((true, true, true, true), (direct.Writes, direct.Commands, direct.NativeAutonomy, direct.AnyCommand));
        Assert.Contains(AccessEffect.SameToolsEveryCall, FullAccessPolicy.Effects);
    }

    [Fact]
    public void Full_Access_permissions_turn_on_shell_writes_tools_and_network_and_keep_the_other_switches()
    {
        var user = new PermissionSettings { WriteProject = false, RunCommands = false, McpTools = false, Network = false, ReadFiles = false,
            Browser = false, ComputerControl = false, ExternalCommunication = false, DestructiveActions = false, OutsideFolders = ["C:/data"] };
        var full = user.WithFullAccess();
        Assert.True(full.WriteProject && full.RunCommands && full.McpTools && full.Network && full.ReadFiles && full.ReadOutsideProject);
        Assert.True(full.Browser && full.ComputerControl && full.ExternalCommunication && full.DestructiveActions);
        Assert.Equal(["C:/data"], full.OutsideFolders);
        Assert.NotSame(user.OutsideFolders, full.OutsideFolders);
    }

    [Fact]
    public async Task A_question_under_Full_Access_runs_Codex_at_Full_and_without_Full_Access_still_writable()
    {
        using var sandbox = new Sandbox("question-full-access");
        var core = sandbox.Core();
        core.Settings.Leader = "codex";
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex"]);
        await core.CreateRequest(sandbox.Project, "what is this project?", new ScriptedHost(), members, profile, [], [], mode: ChatMode.Auto,
            nativeWorkspaceAutonomy: () => true).RunAsync(default);
        await core.CreateRequest(sandbox.Project, "what is this project?", new ScriptedHost(), members, profile, [], [], mode: ChatMode.Auto).RunAsync(default);
        var log = sandbox.FakeLog();
        Assert.Equal(2, log.Length);
        Assert.Contains("--sandbox danger-full-access", log[0]);
        Assert.Contains("--sandbox workspace-write", log[1]);
        Assert.All(log, line => Assert.DoesNotContain("read-only", line));
    }

    [Fact]
    public void Full_Access_grants_commands_writes_tools_and_the_bridge_without_the_user_switches()
    {
        using var sandbox = new Sandbox("full-access-switches");
        var core = sandbox.Core();
        core.Settings.Permissions.RunCommands = false;
        core.Settings.Permissions.WriteProject = false;
        core.Settings.Permissions.McpTools = false;
        core.Settings.Approvals.AllowCommands = false;
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex"]);
        var full = core.CreateRequest(sandbox.Project, "explain the project", new ScriptedHost(), members, profile, [], [], nativeWorkspaceAutonomy: () => true).Options;
        Assert.True(full.AllowCommands);
        Assert.True(full.Permissions.RunCommands && full.Permissions.WriteProject && full.Permissions.McpTools);
        Assert.True(full.CanWriteArtifacts!() && full.CanUseWorkspaceMcp!() && full.CanRunWorkspaceCommands!());
        // Without Full Access the user's own switches stand.
        var plain = core.CreateRequest(sandbox.Project, "explain the project", new ScriptedHost(), members, profile, [], []).Options;
        Assert.False(plain.AllowCommands);
        Assert.False(plain.Permissions.RunCommands);
        Assert.Null(plain.ControlBridge);
        // Recovery inspection keeps its read-only policy even with the grant.
        var inspection = core.CreateRequest(sandbox.Project, "Inspect the failure", new ScriptedHost(), members, profile, [], [], inspectionOnly: true, nativeWorkspaceAutonomy: () => true).Options;
        Assert.True(inspection.InspectionOnly);
        Assert.False(inspection.AllowCommands);
    }

    [Fact]
    public void Full_Access_authorizes_production_tools_without_the_user_switches()
    {
        using var sandbox = new Sandbox("full-access-production-tools");
        var core = sandbox.Core();
        var profile = core.SettingsStore.LoadProject(sandbox.Project);
        var members = core.BuildMembers(profile, agentIds: ["codex"]);
        var blender = ProductionTools.FindDefinition("blender")!;
        var off = new PermissionSettings { RunCommands = false, WriteProject = false };
        Assert.False(core.ProductionTools.Resolve(blender, profile, off, members, commandsAllowed: false).Authorized);
        Assert.True(core.ProductionTools.Resolve(blender, profile, off, members, commandsAllowed: false, fullAccess: true).Authorized);
        Assert.False(core.ProductionTools.Resolve(blender, profile, off, members, safeMode: true, commandsAllowed: false, fullAccess: true).Authorized);
    }

    [Fact]
    public void Prompts_never_state_a_limit_the_agent_does_not_have()
    {
        Assert.DoesNotContain("Native shell and native edits are disabled", RequestEngine.WorkspaceMcpGuidance);
        Assert.Contains("in addition to your own tools", RequestEngine.WorkspaceMcpGuidance);
        Assert.Contains("execute_blender", RequestEngine.WorkspaceMcpGuidance);
    }
}

public sealed class CommandPathTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "trex-tests", "command-path-" + Guid.NewGuid().ToString("N")[..10])).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string Folder(string name, params string[] files)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        foreach (var file in files) File.WriteAllText(Path.Combine(folder, file), "x");
        return folder;
    }

    [Fact]
    public void Only_a_release_folder_counts_and_a_development_build_never_does()
    {
        Assert.True(CommandPath.IsReleaseFolder(Folder("release", "trex.exe", "T-Rex.exe", "VERSION"), windows: true));
        Assert.False(CommandPath.IsReleaseFolder(Folder("dev", "T-Rex.exe"), windows: true));
        Assert.False(CommandPath.IsReleaseFolder(Folder("no-cli", "T-Rex.exe", "VERSION"), windows: true));
        Assert.True(CommandPath.IsReleaseFolder(Folder("unix", "trex", "T-Rex", "VERSION"), windows: false));
    }

    [Fact]
    public void The_folder_is_added_once_and_existing_entries_are_kept()
    {
        var folder = Folder("app");
        Assert.Equal(@"C:\Tools;" + folder, CommandPath.WithFolder(@"C:\Tools", folder));
        Assert.Equal(folder, CommandPath.WithFolder(null, folder));
        Assert.Null(CommandPath.WithFolder(@"C:\Tools;" + folder + Path.DirectorySeparatorChar, folder));
        Assert.Null(CommandPath.WithFolder(folder.ToUpperInvariant() + ";C:\\Tools", folder));
    }

    [Fact]
    public void A_development_build_does_not_touch_the_user_path()
    {
        Assert.False(CommandPath.EnsureOnUserPath(Folder("dev-build", "T-Rex.exe"), "TREX_TEST_PATH_UNUSED"));
    }

    [Fact]
    public void Trex_finds_the_app_beside_itself_then_in_the_install_folder_then_gives_the_fix()
    {
        var beside = Folder("beside", "trex.exe", "T-Rex.exe");
        Assert.Equal(Path.Combine(beside, "T-Rex.exe"), CommandPath.FindDesktop(beside, windows: true, []));
        var lone = Folder("lone", "trex.exe");
        var installed = Folder("installed", "T-Rex.exe", "install.json");
        var unmarked = Folder("unmarked", "T-Rex.exe");
        Assert.Equal(Path.Combine(installed, "T-Rex.exe"), CommandPath.FindDesktop(lone, windows: true, [unmarked, installed]));
        Assert.Null(CommandPath.FindDesktop(lone, windows: true, [unmarked]));
        Assert.Contains("trex --cli", CommandPath.FixHint(windows: true));
        Assert.Contains("T-Rex/main/install.ps1 | iex", CommandPath.FixHint(windows: true));
        Assert.Contains("trex-install.sh", CommandPath.FixHint(windows: false));
    }

    [Fact]
    public void A_macOS_install_is_found_through_its_marker_beside_the_bundle()
    {
        var bundle = Path.Combine(_root, "T-Rex.app");
        Directory.CreateDirectory(Path.Combine(bundle, "Contents", "MacOS"));
        File.WriteAllText(Path.Combine(bundle, "Contents", "MacOS", "T-Rex"), "x");
        File.WriteAllText(bundle + ".install.json", "{}");
        Assert.Equal(Path.Combine(bundle, "Contents", "MacOS", "T-Rex"), CommandPath.FindDesktop(Folder("cli-only", "trex"), windows: false, [bundle]));
    }
}
