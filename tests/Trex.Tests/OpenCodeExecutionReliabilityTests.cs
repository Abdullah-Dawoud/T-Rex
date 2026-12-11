using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

public sealed class OpenCodeExecutionReliabilityTests
{
    [Fact]
    public async Task A_refused_write_and_missing_output_cannot_become_a_complete_Ask_result()
    {
        using var box = new Sandbox("false-complete");
        var session = await Ask(box, "reliability-false-success", projectless: true);
        Assert.False(File.Exists(Path.Combine(box.Project, "fixture.txt")));
        Assert.Equal(SessionStatus.Failed, session.Status);
        Assert.DoesNotContain("fixture.txt was created", session.Outcome!.Reason);
        Assert.DoesNotContain("fixture.txt was created", session.PartialResponse);
        Assert.Equal("provider_permission_unanswered", Assert.Single(session.Runs).ProviderFailureCode);
        Assert.Contains(session.Events, e => e.Kind == RuntimeEventKind.CommandCompleted && e.ExitCode == 1 && e.State == "Failed");
    }

    [Theory]
    [InlineData("reliability-read-refusal", "fixture.txt")]
    [InlineData("reliability-unknown-target", "target was not reported")]
    public async Task A_structured_read_refusal_reports_the_actual_target_or_its_absence(string mode, string detail)
    {
        using var box = new Sandbox("read-refusal");
        var session = await Ask(box, mode);
        Assert.Equal(SessionStatus.Failed, session.Status);
        Assert.Contains(detail, session.Outcome!.Reason);
        Assert.DoesNotContain(box.Project, session.Outcome.Reason);
        Assert.Equal("provider_permission_unanswered", Assert.Single(session.Runs).ProviderFailureCode);
        Assert.DoesNotContain(session.Events, e => e.Kind == RuntimeEventKind.FileRead);
    }

    [Fact]
    public async Task A_nonzero_command_exit_is_not_a_refusal_or_a_success_and_does_not_replay()
    {
        using var box = new Sandbox("os-error");
        var session = await Ask(box, "reliability-command-error");
        var command = Assert.Single(session.Events, e => e.Kind == RuntimeEventKind.CommandCompleted);
        Assert.Equal(7, command.ExitCode);
        Assert.Equal("Failed", command.State);
        var run = Assert.Single(session.Runs);
        Assert.True(run.SideEffectsPossible);
        Assert.NotEqual("provider_permission_unanswered", run.ProviderFailureCode);
    }

    [Fact]
    public async Task Reported_outputs_survive_the_saved_event_with_stream_identity_and_limits()
    {
        using var box = new Sandbox("native-evidence");
        var session = await Ask(box, "reliability-output");
        var commands = session.Events.Where(e => e.Kind == RuntimeEventKind.CommandCompleted).ToArray();
        Assert.Equal(3, commands.Length);
        Assert.Single(session.Events, e => e.Kind == RuntimeEventKind.CommandStarted && e.NativeId == "one");
        Assert.Contains("Combined output", commands[0].Detail);
        Assert.Contains("combined fixture", commands[0].Detail);
        Assert.DoesNotContain("fixture-only-secret", commands[0].Detail);
        Assert.DoesNotContain("\u001b", commands[0].Detail, StringComparison.Ordinal);
        Assert.True(commands[0].OutputTruncated);
        Assert.Null(commands[0].Stdout);
        Assert.Null(commands[0].Stderr);
        Assert.Equal("", commands[1].Stdout);
        Assert.Equal("recorded error stream", commands[1].Stderr);
        Assert.Null(commands[2].Stdout);
        Assert.Null(commands[2].Stderr);
        Assert.Empty(commands[2].Detail);
    }

    [Theory]
    [InlineData("reliability-auth", RunOutcome.AuthRequired, AgentAvailabilityState.AuthenticationRequired)]
    [InlineData("reliability-transport", RunOutcome.Failed, AgentAvailabilityState.Disconnected)]
    public async Task Startup_banner_does_not_hide_a_later_diagnostic(string mode, RunOutcome outcome, AgentAvailabilityState state)
    {
        using var box = new Sandbox("provider-diagnostic");
        box.Mode("opencode", mode);
        var adapter = new OpenCodeAdapter(new ProcessRunner(box.Platform), box.Platform);
        var result = await adapter.RunAsync(new() { Id = adapter.Id, Name = adapter.Name, Path = Sandbox.FakeAgentPath, Version = "2.1.0" },
            new() { Prompt = "Synthetic fixture", WorkingDirectory = box.Project }, default);
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(state, AgentAvailability.FromResult(result).State);
        if (state == AgentAvailabilityState.Disconnected) Assert.Equal("stream_interrupted", result.Failure?.Code);
    }

    [Theory]
    [InlineData("reliability-normal-output")]
    [InlineData("reliability-optional-read")]
    [InlineData("reliability-recovered")]
    public async Task Useful_text_and_independently_present_recovery_still_complete(string mode)
    {
        using var box = new Sandbox("positive-control");
        var session = await Ask(box, mode);
        Assert.Equal(SessionStatus.Complete, session.Status);
        if (mode == "reliability-recovered") Assert.Equal("verified result", File.ReadAllText(Path.Combine(box.Project, "fixture.txt")));
    }

    [Fact]
    public async Task A_failed_optional_command_beside_a_truthful_answer_stays_a_successful_run()
    {
        // Independent-lane fixture reproduced on this candidate: one command worked, one optional probe failed, and the answer says so.
        using var box = new Sandbox("optional-command");
        box.Mode("opencode", "reliability-optional-command");
        var adapter = new OpenCodeAdapter(new ProcessRunner(box.Platform), box.Platform);
        var events = new List<AgentActivity>();
        var result = await adapter.RunAsync(new() { Id = adapter.Id, Name = adapter.Name, Path = Sandbox.FakeAgentPath, Version = "2.1.0" },
            new() { Prompt = "Check the folder", WorkingDirectory = box.Project, AllowWrites = false, AllowCommands = true,
                OnActivity = item => { lock (events) events.Add(item); } }, CancellationToken.None);
        Assert.True(result.Success, result.Reason);
        Assert.Contains("I could not read the probe", result.Text, StringComparison.Ordinal);
        var failed = Assert.Single(events, item => item.State == "Failed");
        Assert.Equal(1, failed.ExitCode);
        Assert.Equal("fixture probe missing", failed.Command);
        Assert.Contains(events, item => item.State == "Completed" && item.Command == "fixture list");
        Assert.True(result.SideEffectsPossible);
    }

    [Fact]
    public async Task The_same_stream_with_no_answer_is_not_a_successful_run()
    {
        using var box = new Sandbox("failed-command-no-answer");
        box.Mode("opencode", "reliability-failed-command-no-answer");
        var adapter = new OpenCodeAdapter(new ProcessRunner(box.Platform), box.Platform);
        var result = await adapter.RunAsync(new() { Id = adapter.Id, Name = adapter.Name, Path = Sandbox.FakeAgentPath, Version = "2.1.0" },
            new() { Prompt = "Check the folder", WorkingDirectory = box.Project, AllowWrites = false, AllowCommands = true }, CancellationToken.None);
        Assert.False(result.Success);
        Assert.True(result.Reason.Length > 0);
    }

    private static Task<Session> Ask(Sandbox box, string mode, bool projectless = false)
    {
        box.Mode("opencode", mode);
        var adapter = new OpenCodeAdapter(new ProcessRunner(box.Platform), box.Platform);
        var member = new TeamMember(adapter, null, null, true, PrivacyKind.Local);
        var engine = new RequestEngine(new RequestOptions { Project = box.Project, Projectless = projectless, Request = "Explain what happened to the file in this fixture.",
            ChosenMode = ChatMode.Ask, Members = [member], Leader = member, AutomaticRecovery = false }, new AgentRegistry(box.Platform, [adapter]), new ScriptedHost());
        return engine.RunAsync(CancellationToken.None);
    }
}
