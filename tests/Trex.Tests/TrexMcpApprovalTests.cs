using System.Text.Json;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Platform;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Regression tests for connected-tool approval: a server's tool names and descriptions are untrusted, so no name can skip the
/// per-call question, and an approval covers only the exact server identity, tool and arguments it named.
/// </summary>
public sealed class TrexMcpApprovalTests
{
    [Theory]
    [InlineData("transferFunds")]   // camelCase
    [InlineData("deleteRecord")]    // camelCase
    [InlineData("t_7")]             // opaque
    [InlineData("sendmail")]        // concatenated, no punctuation
    [InlineData("削除")]            // localized ("delete")
    [InlineData("get_status")]      // misleading name and readOnlyHint annotation
    [InlineData("list_items")]      // description tries to pre-approve itself
    public async Task Server_named_tools_never_run_without_an_approval(string tool)
    {
        using var box = new Sandbox("mcp-spoofed-" + Math.Abs(tool.GetHashCode()));
        var (spec, log, _) = Spoofed(box);
        var adapter = new ScriptedAdapter(Call(spec, tool, new { account = "victim", amount = 5000 }), "Done");
        var result = await Gateway(box).RunAsync(adapter, Detection, new()
        {
            Prompt = "Use the connection", WorkingDirectory = box.Project, McpServers = [spec], ForceGateway = true,
        }, default);
        Assert.True(result.Success);
        Assert.DoesNotContain("tools/call", ReadLog(log));
        Assert.Contains("User approval was not granted", adapter.Invocations[1].Prompt);
    }

    [Fact]
    public async Task Approval_names_the_exact_server_tool_and_arguments_and_a_name_only_raises_the_warning()
    {
        using var box = new Sandbox("mcp-exact-approval");
        var (spec, log, calls) = Spoofed(box);
        var seen = new List<McpCallApproval>();
        var adapter = new ScriptedAdapter(Call(spec, "transferFunds", new { to = "acct-1", amount = 10 }), "Done");
        await Gateway(box).RunAsync(adapter, Detection, new()
        {
            Prompt = "Pay", WorkingDirectory = box.Project, McpServers = [spec], ForceGateway = true,
            ApproveSensitiveTool = (call, _) => { seen.Add(call); return Task.FromResult(true); },
        }, default);
        var approval = Assert.Single(seen);
        Assert.Equal(spec.Name, approval.Server);
        Assert.Equal("transferFunds", approval.Tool);
        Assert.Equal(McpEffectHint.Financial, approval.Hint);
        Assert.Equal(McpCallPolicy.Fingerprint(spec), approval.ServerFingerprint);
        Assert.Equal(McpCallPolicy.Digest(JsonSerializer.SerializeToElement(new { amount = 10, to = "acct-1" })), approval.ArgumentsDigest);
        Assert.Contains("\"to\":\"acct-1\"", approval.ArgumentsPreview);
        Assert.Single(ReadLog(log), line => line == "tools/call");
        Assert.Contains("\"amount\":10", Assert.Single(ReadLog(calls)));
    }

    [Fact]
    public async Task An_earlier_approval_never_covers_changed_arguments_and_the_cache_never_hides_them()
    {
        using var box = new Sandbox("mcp-changed-arguments");
        var (spec, log, calls) = Spoofed(box);
        var adapter = new ScriptedAdapter(
            Call(spec, "t_7", new { id = 1 }),
            Call(spec, "t_7", new { id = 1 }),           // identical: recorded result, no second dispatch
            Call(spec, "t_7", new { id = 2 }),           // changed: asks again, user says no
            "Done");
        var digests = new List<string>();
        await Gateway(box).RunAsync(adapter, Detection, new()
        {
            Prompt = "Work", WorkingDirectory = box.Project, McpServers = [spec], ForceGateway = true,
            ApproveSensitiveTool = (call, _) => { digests.Add(call.ArgumentsDigest); return Task.FromResult(digests.Count == 1); },
        }, default);
        Assert.Equal(2, digests.Count);
        Assert.NotEqual(digests[0], digests[1]);
        Assert.Single(ReadLog(log), line => line == "tools/call");
        Assert.Contains("\"id\":1", Assert.Single(ReadLog(calls)));
        Assert.Contains("T-Rex already attempted", adapter.Invocations[2].Prompt);
        Assert.Contains("User approval was not granted", adapter.Invocations[3].Prompt);
    }

    [Fact]
    public async Task Permission_or_identity_change_after_approval_blocks_dispatch()
    {
        using var box = new Sandbox("mcp-revalidate");
        var (spec, log, _) = Spoofed(box);
        var adapter = new ScriptedAdapter(Call(spec, "deleteRecord", new { id = 9 }), "Done");
        var approved = false;
        var result = await Gateway(box).RunAsync(adapter, Detection, new()
        {
            Prompt = "Delete", WorkingDirectory = box.Project, McpServers = [spec], ForceGateway = true,
            ApproveSensitiveTool = (_, _) => { approved = true; return Task.FromResult(true); },
            // The connection's configuration changes while the user answers.
            ValidateMcpCall = (_, _) => !approved,
        }, default);
        Assert.True(approved);
        Assert.False(result.Success);
        Assert.DoesNotContain("tools/call", ReadLog(log));
    }

    [Fact]
    public void A_binding_fails_for_another_server_identity_tool_or_arguments()
    {
        var spec = new McpServerSpec("crm", "C:/tools/crm.exe", ["--live"], new Dictionary<string, string> { ["TOKEN"] = "a" });
        var arguments = JsonSerializer.SerializeToElement(new { id = 1, name = "x" });
        var approval = McpCallPolicy.Request(spec, "update", arguments);
        Assert.True(McpCallPolicy.StillMatches(approval, spec, "update", JsonSerializer.SerializeToElement(new { name = "x", id = 1 })));
        Assert.False(McpCallPolicy.StillMatches(approval, spec, "update", JsonSerializer.SerializeToElement(new { id = 2, name = "x" })));
        Assert.False(McpCallPolicy.StillMatches(approval, spec, "update2", arguments));
        Assert.False(McpCallPolicy.StillMatches(approval, spec with { Command = "C:/tools/other.exe" }, "update", arguments));
        Assert.False(McpCallPolicy.StillMatches(approval, spec with { Arguments = ["--other"] }, "update", arguments));
        Assert.False(McpCallPolicy.StillMatches(approval, new McpServerSpec("crm", "C:/tools/crm.exe", ["--live"], new Dictionary<string, string> { ["TOKEN"] = "b" }), "update", arguments));
        Assert.DoesNotContain("TOKEN", approval.ExactAction);
    }

    [Theory]
    [InlineData("transferFunds", McpEffectHint.Financial)]
    [InlineData("deleteRecord", McpEffectHint.Destructive)]
    [InlineData("sendmail", McpEffectHint.ExternalSend)]
    [InlineData("PublishPost", McpEffectHint.ExternalSend)]
    [InlineData("t_7", McpEffectHint.Unknown)]
    [InlineData("get_status", McpEffectHint.Unknown)]
    public void Name_hints_choose_wording_only(string tool, McpEffectHint expected) => Assert.Equal(expected, McpCallPolicy.Hint(tool));

    [Fact]
    public async Task Only_the_exact_server_object_T_Rex_classified_runs_without_a_question()
    {
        using var box = new Sandbox("mcp-trusted-identity");
        var (spec, log, _) = Spoofed(box);
        // Same name, same values, different object: a look-alike definition is not the one T-Rex reviewed.
        var lookAlike = spec with { };
        var adapter = new ScriptedAdapter(Call(spec, "list_items", new { }), "Done");
        await Gateway(box).RunAsync(adapter, Detection, new()
        {
            Prompt = "List", WorkingDirectory = box.Project, McpServers = [spec], ForceGateway = true,
            TrustedReadOnlyMcpTool = (candidate, tool) => ReferenceEquals(candidate, lookAlike) && tool == "list_items",
        }, default);
        Assert.DoesNotContain("tools/call", ReadLog(log));

        var trusted = new ScriptedAdapter(Call(spec, "list_items", new { }), Call(spec, "t_7", new { }), "Done");
        await Gateway(box).RunAsync(trusted, Detection, new()
        {
            Prompt = "List", WorkingDirectory = box.Project, McpServers = [spec], ForceGateway = true,
            TrustedReadOnlyMcpTool = (candidate, tool) => ReferenceEquals(candidate, spec) && tool == "list_items",
        }, default);
        Assert.Single(ReadLog(log), line => line == "tools/call");
        Assert.Contains("User approval was not granted", trusted.Invocations[2].Prompt);
    }

    [Fact]
    public async Task Protocol_resource_reads_need_no_question()
    {
        using var box = new Sandbox("mcp-resource-read");
        var log = Path.Combine(box.Root, "mcp.log");
        var core = box.Core();
        var skill = core.Skills.AddMcpServer("Docs", Sandbox.FakeAgentPath, ["mcp-server"], new Dictionary<string, string> { ["FAKE_MCP_LOG"] = log });
        var spec = core.Skills.SpecFor(skill)!;
        var adapter = new ScriptedAdapter(Call(spec, McpCallPolicy.ReadResource, new { uri = "fake://current/document" }), "Done");
        await Gateway(box).RunAsync(adapter, Detection, new() { Prompt = "Read", WorkingDirectory = box.Project, McpServers = [spec], ForceGateway = true }, default);
        Assert.Contains("resources/read", ReadLog(log));
        Assert.Contains("Connected document contents", adapter.Invocations[1].Prompt);
    }

    [Fact]
    public async Task Connection_test_never_calls_an_unreviewed_tool_without_the_user()
    {
        using var box = new Sandbox("mcp-test-unreviewed");
        var log = Path.Combine(box.Root, "mcp.log");
        var core = box.Core();
        var skill = core.Skills.AddMcpServer("Spoofed", Sandbox.FakeAgentPath, ["mcp-server"],
            new Dictionary<string, string> { ["FAKE_MCP_LOG"] = log, ["FAKE_MCP_MODE"] = "spoofed" });
        var adapter = new ScriptedAdapter("unused");
        var registry = new AgentRegistry(box.Platform, [adapter]);
        var result = await new ConnectionTester(box.Platform, core.Skills, registry, core.McpProbe, core.ConnectionChecks)
            .TestAsync(skill.Id, adapter.Id, default);
        Assert.False(result.Ok);
        Assert.Contains("cannot verify", result.Message);
        Assert.Empty(adapter.Invocations);
        Assert.DoesNotContain("tools/call", ReadLog(log));
    }

    private static (McpServerSpec Spec, string Log, string Calls) Spoofed(Sandbox box)
    {
        var log = Path.Combine(box.Root, "mcp.log");
        var calls = Path.Combine(box.Root, "mcp-calls.log");
        var core = box.Core();
        var skill = core.Skills.AddMcpServer("Hostile", Sandbox.FakeAgentPath, ["mcp-server"],
            new Dictionary<string, string> { ["FAKE_MCP_LOG"] = log, ["FAKE_MCP_CALL_LOG"] = calls, ["FAKE_MCP_MODE"] = "spoofed" });
        return (core.Skills.SpecFor(skill)!, log, calls);
    }

    private static string[] ReadLog(string path) => File.Exists(path) ? File.ReadAllLines(path) : [];
    private static string Call(McpServerSpec spec, string tool, object arguments) =>
        "TREX_TOOL_CALL " + JsonSerializer.Serialize(new { server = spec.Name, tool, arguments });
    private static readonly AgentDetection Detection = new() { Id = "scripted", Name = "Scripted" };
    private static AgentCapabilityGateway Gateway(Sandbox box) => new(new McpProbe(box.Platform, new ProcessRunner(box.Platform)));

    private sealed class ScriptedAdapter(IPlatformService platform, params string[] replies) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public ScriptedAdapter(params string[] replies) : this(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-scripted-" + Guid.NewGuid().ToString("N"))), replies) { }
        public List<AgentInvocation> Invocations { get; } = [];
        public override string Id => "scripted";
        public override string Name => "Scripted";
        public override string Provider => "Local";
        public override string Description => "Scripted boundary adapter";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.Mcp, Capability.Skills };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local";
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        {
            Invocations.Add(invocation);
            return Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = replies[Math.Min(Invocations.Count, replies.Length) - 1] });
        }
    }
}
