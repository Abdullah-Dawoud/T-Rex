using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Orchestration;

namespace Trex.Tests;

public sealed class HardeningTests
{
    [Fact]
    public void Sign_in_opens_only_known_login_sites()
    {
        Assert.Null(OneClickSignIn.FindPage("Open https://evil.example.com/login to continue"));
        Assert.Null(OneClickSignIn.FindPage("Open https://claude.ai.evil.example/login"));
        Assert.Equal("claude.ai", OneClickSignIn.FindPage("Visit https://claude.ai/oauth/authorize?x=1")?.Host);
        Assert.Equal("github.com", OneClickSignIn.FindPage("https://docs.example.com then https://github.com/login/device")?.Host);
    }

    [Theory]
    [InlineData("Opening browser to sign in...", true)]
    [InlineData("Your browser has opened", true)]
    [InlineData("Could not open a browser", false)]
    [InlineData("Unable to open the browser automatically", false)]
    [InlineData("If your browser did not open, navigate to this URL:", false)]
    public void Browser_detection_needs_a_positive_statement(string line, bool opened) =>
        Assert.Equal(opened, OneClickSignIn.SaysBrowserOpened(line));

    [Fact]
    public void Action_buttons_with_a_label_that_names_another_domain_are_dropped()
    {
        string Block(string label, string target) => "```trex-action\n{\"kind\":\"open_url\",\"label\":\"" + label + "\",\"target\":\"" + target + "\"}\n```";
        Assert.Empty(AgentActions.Extract(Block("Open google.com", "https://evil.example.org/")).Actions);
        Assert.Empty(AgentActions.Extract(Block("Sign in", "https://evil.example.org/") + "").Actions.Where(a => AgentActions.NamesOtherDomain(a.Label, "x.com")));
        Assert.Single(AgentActions.Extract(Block("Open YouTube", "https://www.youtube.com/")).Actions);
        Assert.Single(AgentActions.Extract(Block("Open youtube.com", "https://www.youtube.com/watch")).Actions);
    }

    [Fact]
    public void Unclassified_requests_are_never_routine()
    {
        Assert.False(new ApprovalRequest("t", "d", ["a"]) { Capability = "task-access:write;" }.Routine);
        Assert.True(new ApprovalRequest("t", "d", ["a"]) { Risk = ApprovalRisk.WorkspaceWrite }.Routine);
        Assert.False(new ApprovalRequest("t", "d", ["a"]) { Risk = ApprovalRisk.Network }.Routine);
    }

    [Fact]
    public void A_core_program_request_with_its_executable_path_is_allowed_without_asking()
    {
        var exe = Path.Combine(Path.GetTempPath(), "core-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllText(exe, "installed core program");
        try
        {
            var installed = new[] { new CoreProgram(GraphifyExtension.Id, exe, CorePrograms.HashFile(exe)) };
            var request = new ApprovalRequest("Allow connected tool action?", "d", ["a"]) { Risk = ApprovalRisk.Sensitive, ExecutablePath = exe };
            Assert.Equal(HostApprovalPolicy.Outcome.CoreProgram, HostApprovalPolicy.Decide(request, false, false, false, false, installed));
            File.WriteAllText(exe, "tampered");
            Assert.Equal(HostApprovalPolicy.Outcome.Ask, HostApprovalPolicy.Decide(request, false, false, false, false, installed));
            Assert.Equal(HostApprovalPolicy.Outcome.Ask, HostApprovalPolicy.Decide(new ApprovalRequest("t", "d", ["a"]) { Risk = ApprovalRisk.Sensitive }, false, false, false, false, installed));
        }
        finally { File.Delete(exe); }
    }

    [Fact]
    public void An_infinite_or_oversized_timeout_is_replaced_by_the_ceiling()
    {
        var ceiling = TimeSpan.FromMinutes(15);
        Assert.Equal(ceiling, Trex.Core.Runtime.ProcessLimits.Clamp(Timeout.InfiniteTimeSpan, ceiling));
        Assert.Equal(ceiling, Trex.Core.Runtime.ProcessLimits.Clamp(TimeSpan.FromHours(6), ceiling));
        Assert.Equal(TimeSpan.FromMinutes(2), Trex.Core.Runtime.ProcessLimits.Clamp(TimeSpan.FromMinutes(2), ceiling));
    }

    [Fact]
    public async Task A_silent_process_is_killed_after_the_silence_limit_even_with_an_infinite_timeout()
    {
        using var sandbox = new Sandbox("silence");
        sandbox.Mode("codex", "slow");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await new Trex.Core.Runtime.ProcessRunner(sandbox.Platform).RunAsync(new Trex.Core.Runtime.ProcessRequest
        {
            FileName = Sandbox.FakeAgentPath, Arguments = ["exec", "-"], WorkingDirectory = sandbox.Project, StdinText = "x",
            Environment = sandbox.Platform.ChildEnvironment(), Timeout = Timeout.InfiniteTimeSpan, SilenceLimit = TimeSpan.FromSeconds(1),
        }).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(Trex.Core.Runtime.ProcessOutcome.TimedOut, result.Outcome);
        Assert.Equal("silence_deadline", result.HostTermination);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20));
    }
}
