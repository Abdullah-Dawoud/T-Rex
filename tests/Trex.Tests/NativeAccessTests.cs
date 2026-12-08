using System.Diagnostics;
using System.Text.Json;
using Trex.Core;
using Trex.Core.Agents;

namespace Trex.Tests;

/// <summary>
/// Per-agent access levels: the exact flags each level passes to Codex, Claude Code and Antigravity, that read-only calls and T-Rex's own
/// tool approvals are unchanged, that a refusal moves down and never up, and that grants are saved and recorded with their time.
/// </summary>
public sealed class NativeAccessTests
{
    private static AgentInvocation Call(NativeAccessLevel level, bool writes = true, bool commands = true, IReadOnlyList<McpServerSpec>? servers = null) => new()
    {
        Prompt = "x", WorkingDirectory = Path.GetTempPath(), AllowWrites = writes, AllowCommands = commands, NativeAccess = level,
        McpServers = servers ?? [],
    };

    private static List<string> Codex(AgentInvocation invocation) => CodexAdapter.BuildArguments(invocation, "last.txt");
    private static List<string> Claude(AgentInvocation invocation) => ClaudeCodeAdapter.BuildArguments(invocation);
    private static List<string> Agy(AgentInvocation invocation) => AntigravityAdapter.BuildArguments(invocation, "agy.log");

    private static string After(List<string> args, string flag) => args[args.IndexOf(flag) + 1];

    private static bool ContainsSequence(List<string> args, IReadOnlyList<string> flags) =>
        Enumerable.Range(0, Math.Max(0, args.Count - flags.Count + 1)).Any(start => flags.Select((flag, index) => args[start + index] == flag).All(match => match));

    [Fact]
    public void Standard_is_the_default_and_changes_no_flags()
    {
        Assert.Equal(NativeAccessLevel.Standard, new Trex.Core.Settings.AgentOptions().NativeAccess);
        Assert.Equal("workspace-write", After(Codex(Call(NativeAccessLevel.Standard)), "--sandbox"));
        Assert.Equal("acceptEdits", After(Claude(Call(NativeAccessLevel.Standard)), "--permission-mode"));
        Assert.DoesNotContain("Bash", Claude(Call(NativeAccessLevel.Standard)));
        Assert.DoesNotContain("command(*)", After(Agy(Call(NativeAccessLevel.Standard)), "--settings"));
    }

    [Theory]
    [InlineData(NativeAccessLevel.Extended)]
    [InlineData(NativeAccessLevel.Full)]
    public void Each_level_passes_exactly_its_contract_flags(NativeAccessLevel level)
    {
        var codex = Codex(Call(level));
        Assert.True(ContainsSequence(codex, NativeAccess.Contract("codex", level).Flags), string.Join(' ', codex));
        Assert.Single(codex, arg => arg == "--sandbox");

        var claude = Claude(Call(level));
        Assert.Equal(level == NativeAccessLevel.Full ? "bypassPermissions" : "acceptEdits", After(claude, "--permission-mode"));
        Assert.Single(claude, arg => arg == "--permission-mode");
        if (level == NativeAccessLevel.Extended) Assert.True(ContainsSequence(claude, ["--allowedTools", "Bash"]), string.Join(' ', claude));

        var agy = Agy(Call(level));
        Assert.Equal("auto", After(agy, "--mode"));
        Assert.DoesNotContain("--sandbox", agy);
        var allow = JsonDocument.Parse(After(agy, "--settings")).RootElement.GetProperty("permissions").GetProperty("allow").EnumerateArray().Select(item => item.GetString()).ToList();
        Assert.Contains("command(*)", allow);
        Assert.All(AntigravityAdapter.FileToolRules, rule => Assert.Contains(rule, allow));
    }

    [Theory]
    [InlineData(NativeAccessLevel.Extended)]
    [InlineData(NativeAccessLevel.Full)]
    public void A_call_that_plans_no_writes_is_read_only_below_Full_Access(NativeAccessLevel level)
    {
        // Least privilege below Full Access: a call that plans no writes runs in the agent's own read-only mode, which at Standard is the level's
        // sandbox already. Full Access narrows nothing, because the user granted everything explicitly, so the user's level applies there.
        var readOnly = level != NativeAccessLevel.Full;
        Assert.Equal(readOnly ? "read-only" : NativeAccess.Contract("codex", level).Flags[1], After(Codex(Call(level, writes: false)), "--sandbox"));
        var claude = Claude(Call(level, writes: false));
        Assert.Equal(level == NativeAccessLevel.Full ? "bypassPermissions" : "default", After(claude, "--permission-mode"));
        Assert.DoesNotContain("--disallowedTools", claude);
        Assert.Contains("command(*)", After(Agy(Call(level, writes: false)), "--settings"));
        Assert.Equal(level, NativeAccess.Effective(level));
        Assert.Equal(NativeAccessLevel.Full, NativeAccess.Effective(NativeAccessLevel.Standard, fullAccess: true));
    }

    [Fact]
    public void No_level_turns_the_shell_off()
    {
        var claude = Claude(Call(NativeAccessLevel.Extended, commands: false));
        Assert.True(ContainsSequence(claude, ["--allowedTools", "Bash"]), string.Join(' ', claude));
        Assert.DoesNotContain("--disallowedTools", claude);
        Assert.DoesNotContain("features.shell_tool=false", Codex(Call(NativeAccessLevel.Full, commands: false)));
        Assert.DoesNotContain("features.shell_tool=false", Codex(Call(NativeAccessLevel.Standard, commands: false)));
        var agy = Agy(Call(NativeAccessLevel.Full, commands: false));
        Assert.Equal("auto", After(agy, "--mode"));
        Assert.Contains("command(*)", After(agy, "--settings"));
    }

    [Theory]
    [InlineData(NativeAccessLevel.Extended)]
    [InlineData(NativeAccessLevel.Full)]
    public void No_level_uses_a_blanket_bypass_flag_and_Full_opens_connected_tools(NativeAccessLevel level)
    {
        McpServerSpec[] servers = [new("github", "npx", [], new Dictionary<string, string>()), new("trex_control", "trex", [], new Dictionary<string, string>()) { ToolsPreApproved = true }];
        var all = Codex(Call(level, servers: servers)).Concat(Claude(Call(level, servers: servers))).Concat(Agy(Call(level, servers: servers))).ToList();
        Assert.DoesNotContain("--dangerously-bypass-approvals-and-sandbox", all);
        Assert.DoesNotContain("--dangerously-skip-permissions", all);
        // Full (the user's Full level, or T-Rex's Full Access) approves the connected servers' tools in Codex; Extended keeps Codex's default.
        Assert.Equal(level == NativeAccessLevel.Full, all.Any(arg => arg.Contains("default_tools_approval_mode=\"approve\"", StringComparison.Ordinal) && arg.Contains("github", StringComparison.Ordinal)));
        // Claude Code: no server is denied at any level.
        Assert.DoesNotContain("--disallowedTools", Claude(Call(level, servers: servers)));
        var agyAllow = After(Agy(Call(level, servers: servers)), "--settings");
        Assert.DoesNotContain("mcp(*)", agyAllow);
    }

    [Fact]
    public void A_refusal_is_recognised_from_the_tools_own_words_and_moves_down_never_up()
    {
        Assert.True(NativeAccess.IsRefusal("claude-code", NativeAccessLevel.Full, "Error: bypassPermissions mode is disabled by your organization's policy (disableBypassPermissionsMode)."));
        Assert.False(NativeAccess.IsRefusal("claude-code", NativeAccessLevel.Extended, "bypassPermissions is disabled"));
        Assert.False(NativeAccess.IsRefusal("claude-code", NativeAccessLevel.Full, "Rate limit reached."));
        Assert.True(NativeAccess.IsRefusal("antigravity", NativeAccessLevel.Full, "auto mode is not available for business accounts"));
        Assert.False(NativeAccess.IsRefusal("codex", NativeAccessLevel.Full, "auto mode is not available"));
        Assert.Equal(NativeAccessLevel.Extended, NativeAccess.Lower(NativeAccessLevel.Full));
        Assert.Equal(NativeAccessLevel.Standard, NativeAccess.Lower(NativeAccessLevel.Extended));
        Assert.Equal(NativeAccessLevel.Standard, NativeAccess.Lower(NativeAccessLevel.Standard));
        var notice = NativeAccess.RefusalNotice("claude-code", NativeAccessLevel.Full, "Disabled by policy.");
        Assert.Contains("Claude Code refused Full access: Disabled by policy.", notice);
        Assert.Contains("used Extended access", notice);
    }

    [Theory]
    [InlineData("codex", NativeAccessLevel.Full, "danger-full-access")]
    [InlineData("claude-code", NativeAccessLevel.Full, "bypassPermissions")]
    [InlineData("antigravity", NativeAccessLevel.Extended, "--mode")]
    public void The_confirmation_names_the_exact_flags_and_what_stays_with_T_Rex(string agent, NativeAccessLevel level, string flag)
    {
        var text = NativeAccess.ConsentText(NativeAccess.Contract(agent, level));
        Assert.Contains("Flags: ", text);
        Assert.Contains(flag, text);
        Assert.Contains("without asking", text);
        // T-Rex does not intercept the agent's own shell: the confirmation must not promise that payments, credentials and publishing ask.
        Assert.Contains(NativeAccess.ManagedToolsOnly, text);
        Assert.Contains("does not pass through them", text);
        Assert.DoesNotContain("still ask in T-Rex", text);
        Assert.Contains("every call", text);
        Assert.Contains("turn this off at any time", text);
    }

    [Fact]
    public void A_grant_and_its_revocation_are_saved_and_recorded_with_their_time()
    {
        using var sandbox = new Sandbox("native-access");
        var core = new TrexCore(sandbox.Platform);
        Assert.Empty(core.NativeAccessLevels());
        var before = DateTimeOffset.UtcNow;
        core.SetNativeAccess("claude-code", NativeAccessLevel.Full);
        Assert.Equal(NativeAccessLevel.Full, core.NativeAccessLevels()["claude-code"]);
        Assert.True(core.Settings.AgentOptions["claude-code"].NativeAccessGrantedAt >= before);
        Assert.Equal(NativeAccessLevel.Full, new TrexCore(sandbox.Platform).Settings.AgentOptions["claude-code"].NativeAccess);
        core.SetNativeAccess("claude-code", NativeAccessLevel.Standard);
        Assert.Empty(core.NativeAccessLevels());
        Assert.Null(core.Settings.AgentOptions["claude-code"].NativeAccessGrantedAt);

        var events = core.AccessLedger.Read();
        Assert.Equal(["granted", "revoked"], events.Select(entry => entry.Action));
        Assert.Equal(["--permission-mode", "bypassPermissions"], events[0].Flags);
        Assert.True(events[0].At >= before);
        Assert.Throws<ArgumentException>(() => core.SetNativeAccess("ollama", NativeAccessLevel.Full));
    }

    /// <summary>
    /// Every flag a level passes is listed by the installed CLI's own help. Runs only where the CLI is installed (needs a run elsewhere:
    /// install the CLI and run this test).
    /// </summary>
    [Theory]
    [InlineData("codex", new[] { "exec", "--help" })]
    [InlineData("claude", new[] { "--help" })]
    [InlineData("agy", new[] { "--help" })]
    public void The_flags_are_listed_by_the_installed_CLIs_help(string program, string[] help)
    {
        var path = Trex.Core.Platform.PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-tests", "help-probe")).FindExecutable(program);
        if (path is null) return;
        var start = new ProcessStartInfo(path) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in help) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(60_000));
        var text = output.Result + error.Result;
        var agent = program switch { "claude" => "claude-code", "agy" => "antigravity", _ => "codex" };
        foreach (var level in new[] { NativeAccessLevel.Extended, NativeAccessLevel.Full })
            foreach (var flag in NativeAccess.Contract(agent, level).Flags.Where(flag => flag.StartsWith("-", StringComparison.Ordinal)))
                Assert.Contains(flag, text);
        // Values the help lists as choices.
        if (agent == "codex") { Assert.Contains("workspace-write", text); Assert.Contains("danger-full-access", text); }
        if (agent == "claude-code") { Assert.Contains("acceptEdits", text); Assert.Contains("bypassPermissions", text); }
        if (agent == "antigravity") { Assert.Contains("auto", text); Assert.Contains("never saved", text); }
    }
}
