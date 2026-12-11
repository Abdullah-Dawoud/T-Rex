using System.Text;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Two findings from the quality review of ProcessRunner. A program that keeps printing without ending a line is working, not stuck, so the
/// silence deadline counts every byte. And a run whose output stream T-Rex could not read to its end is never a clean success: the reply is
/// still delivered, and the user is told it may be incomplete.
/// </summary>
public sealed class TruncatedStreamTests
{
    private static string PowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    private static string Encoded(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    private const string Plan = """{"goal_status":"COMPLETE","reason":"Nothing left.","verification":"Checked by the fixture.","tasks":[]}""";

    // ------------------------------------------------------------------ the silence deadline counts bytes, not lines

    [Fact]
    public async Task A_program_that_keeps_printing_without_a_line_break_is_not_treated_as_silent()
    {
        using var box = new Sandbox("silence-partial-line");
        // One character every 200 ms for six seconds and never a line break: three times the silence limit, not one finished line. The limit
        // is two seconds rather than one because Windows PowerShell on a busy build machine can take over a second to start.
        var request = OperatingSystem.IsWindows()
            ? new ProcessRequest
            {
                FileName = PowerShell, WorkingDirectory = box.Project, Environment = box.Platform.ChildEnvironment(),
                Timeout = TimeSpan.FromSeconds(60), SilenceLimit = TimeSpan.FromSeconds(2),
                Arguments = ["-NoProfile", "-NonInteractive", "-EncodedCommand",
                    Encoded("$i = 0; while ($i -lt 30) { [Console]::Out.Write('x'); [Console]::Out.Flush(); Start-Sleep -Milliseconds 200; $i++ }")],
            }
            : new ProcessRequest
            {
                FileName = "/bin/sh", WorkingDirectory = box.Project, Environment = box.Platform.ChildEnvironment(),
                Timeout = TimeSpan.FromSeconds(60), SilenceLimit = TimeSpan.FromSeconds(2),
                Arguments = ["-c", "i=0; while [ $i -lt 30 ]; do printf x; sleep 0.2; i=$((i+1)); done"],
            };
        var result = await new ProcessRunner(box.Platform).RunAsync(request).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(ProcessOutcome.Ok, result.Outcome);
        Assert.Null(result.HostTermination);
        // The last line had no line break and is still kept.
        Assert.Equal(new string('x', 30), result.Stdout.Trim());
    }

    // ------------------------------------------------------------------ a handler that throws is not a clean run

    [Fact]
    public async Task A_handler_that_throws_makes_the_run_incomplete_instead_of_clean()
    {
        using var box = new Sandbox("callback-failure");
        var lines = 0;
        var result = await new ProcessRunner(box.Platform).RunAsync(new ProcessRequest
        {
            FileName = OperatingSystem.IsWindows() ? PowerShell : "/bin/sh",
            Arguments = OperatingSystem.IsWindows()
                ? ["-NoProfile", "-NonInteractive", "-EncodedCommand", Encoded("[Console]::Out.Write(\"a`nb`nc`n\")")]
                : ["-c", "printf 'a\\nb\\nc\\n'"],
            WorkingDirectory = box.Project, Environment = box.Platform.ChildEnvironment(),
            OnStdoutLine = _ => { if (++lines == 2) throw new InvalidOperationException("handler bug"); },
        });
        Assert.Equal(ProcessOutcome.Ok, result.Outcome);
        // The line the handler threw on was never processed, so the run is reported as incomplete and the engine tells the user.
        Assert.True(result.StreamsIncomplete);
        Assert.Equal("a\nb\nc", result.Stdout.TrimEnd());
    }

    // ------------------------------------------------------------------ every adapter passes an incomplete stream through

    public static TheoryData<string> Agents => new() { "claude", "codex", "opencode", "agy" };

    private static CliAgentAdapter AdapterFor(string agent, Sandbox box) => agent switch
    {
        "claude" => new ClaudeCodeAdapter(new ProcessRunner(box.Platform), box.Platform),
        "codex" => new CodexAdapter(new ProcessRunner(box.Platform), box.Platform),
        "opencode" => new OpenCodeAdapter(new ProcessRunner(box.Platform), box.Platform),
        _ => new AntigravityAdapter(new ProcessRunner(box.Platform), box.Platform),
    };

    [Theory]
    [MemberData(nameof(Agents))]
    public async Task A_successful_run_whose_stream_was_cut_reports_an_incomplete_stream(string agent)
    {
        // The fake agent leaves a child holding stdout open after it exits, so the runner cannot read the stream to its end. POSIX only: the
        // child inherits stdout through a POSIX shell, and there is no equivalent worth a second platform branch here.
        if (OperatingSystem.IsWindows()) return;
        using var box = new Sandbox($"truncated-{agent}");
        Environment.SetEnvironmentVariable("FAKE_HOLD_STDOUT", "1");
        try
        {
            var adapter = AdapterFor(agent, box);
            var result = await adapter.RunAsync(new() { Id = adapter.Id, Name = adapter.Name, Path = Sandbox.FakeAgentPath },
                new() { Prompt = "Say hello", WorkingDirectory = box.Project, AllowWrites = true, AllowCommands = true }, default);
            Assert.True(result.Success, result.Reason);
            Assert.True(result.StreamsIncomplete);
        }
        finally { Environment.SetEnvironmentVariable("FAKE_HOLD_STDOUT", null); }
    }

    [Fact]
    public async Task A_program_that_exits_leaving_a_process_behind_is_closed_and_the_run_says_so()
    {
        // The shell exits cleanly, but the child it started in the background inherits its stdout and keeps the pipe open, so the drain
        // can never finish. POSIX only: the inheritance is what keeps the pipe open, and there is no equivalent worth a second branch.
        if (OperatingSystem.IsWindows()) return;
        using var box = new Sandbox("leftover-close");
        var result = await new ProcessRunner(box.Platform).RunAsync(new ProcessRequest
        {
            FileName = "/bin/sh", WorkingDirectory = box.Project, Environment = box.Platform.ChildEnvironment(),
            Timeout = TimeSpan.FromSeconds(60), SilenceLimit = TimeSpan.FromSeconds(60), Arguments = ["-c", "sleep 25 &"],
        }).WaitAsync(TimeSpan.FromSeconds(60));

        // The exit was observed, so the run is not a failure. What it could not do is close cleanly, and the run now says so instead of
        // leaving the leftover tree behind without a trace.
        Assert.Equal(ProcessOutcome.Ok, result.Outcome);
        Assert.Equal("leftover_kill", result.HostTermination);
        Assert.True(result.StreamsIncomplete);
    }

    // ------------------------------------------------------------------ the engine tells the user, and still delivers the reply

    [Fact]
    public async Task The_engine_warns_that_a_reply_from_a_cut_stream_may_be_incomplete()
    {
        using var box = new Sandbox("truncated-engine");
        var adapter = new CutStreamAdapter(box.Platform);
        var leader = new TeamMember(adapter, null, null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Say hello", Members = [leader], Leader = leader,
            AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxRounds = 1, AutomaticRecovery = false,
        }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost());
        var session = await engine.RunAsync(default).WaitAsync(TimeSpan.FromSeconds(90));

        Assert.Contains(session.Timeline, entry => entry.Kind == TimelineKind.Warning
            && entry.Text.Contains("could not read the end of its output stream", StringComparison.Ordinal));
        // The reply is still delivered: an incomplete stream is flagged, not thrown away.
        Assert.Equal(RunOutcome.Ok.ToString(), Assert.Single(session.Runs).Outcome);
    }

    /// <summary>Replies with a finished plan whose output stream was cut off, so the engine sees a successful but incomplete run.</summary>
    private sealed class CutStreamAdapter(IPlatformService platform) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public override string Id => "cut-stream";
        public override string Name => "Cut stream fixture";
        public override string Provider => "Fixture local";
        public override string Description => "No model or network";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.Planning, Capability.ReadFiles, Capability.WriteFiles };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "Local fixture";
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = Id, Name = Name, Status = AgentStatus.Supported };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = Plan, StreamsIncomplete = true });
    }
}
