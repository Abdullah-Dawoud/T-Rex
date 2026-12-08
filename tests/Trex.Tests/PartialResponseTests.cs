using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// <see cref="Session.PartialResponse"/> is the only place a half-written answer exists. These tests pin that it survives a failed
/// call, that a successful direct reply clears it, and that the text reaches a continuation prompt verbatim, redacted the same way.
/// </summary>
public sealed class PartialResponseTests
{
    private const string Done = """{"goal_status":"COMPLETE","reason":"Done.","verification":"checked","tasks":[]}""";
    private const string TaskMarker = "YOUR ASSIGNMENT:";
    /// <summary>A token-shaped string built at run time, so no secret-looking literal is committed.</summary>
    private static readonly string SecretToken = "ghp_" + new string('a', 24);
    private static readonly string PartialWithSecret = "Half an answer, the key is " + SecretToken + " and the rest follows.";

    private static AgentRunResult Ok(string text) => new() { Outcome = RunOutcome.Ok, Text = text };

    private static string PlanFor(string executor) =>
        $$"""{"goal_status":"CONTINUE","reason":"One task.","tasks":[{"id":"a","title":"Do it","objective":"Do the thing","executor":"{{executor}}","dependencies":[],"affected_files":[]}]}""";

    [Fact]
    public async Task The_text_a_failed_call_produced_survives_the_request()
    {
        using var box = new Sandbox("partial-survives");
        var solo = FixtureAdapter.Member(box.Platform, "solo", true, run: invocation =>
        {
            if (invocation.Prompt.Contains(TaskMarker))
            {
                invocation.OnResponseText?.Invoke(PartialWithSecret);
                return new AgentRunResult
                {
                    Outcome = RunOutcome.Failed, Reason = "fixture: provider_unavailable",
                    Failure = new(AgentAvailabilityState.TemporarilyUnavailable, "provider_unavailable"), FallbackEligible = true,
                };
            }
            return invocation.Prompt.Contains("TASK RESULTS:\n[{", StringComparison.Ordinal) ? Ok(Done) : Ok(PlanFor("solo"));
        });
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "Do the thing.", Leader = solo, Members = [solo],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"),
            AllowCommands = false, AskBeforeWrites = false, SnapshotBeforeWrites = false, MaxAutoFallbacks = 2,
            Recovery = new() { Mode = RecoveryMode.Preapproved },
        }, new AgentRegistry(box.Platform, [solo.Adapter]), new ScriptedHost(), new SessionStore(box.Platform.Paths.Sessions));
        var session = await engine.RunAsync(default);

        Assert.NotEqual(SessionStatus.Complete, session.Status);
        Assert.Contains("Half an answer", session.PartialResponse, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretToken, session.PartialResponse, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", session.PartialResponse, StringComparison.Ordinal);
        // The checkpoint a continuation starts from carries the same text, redacted the same way.
        Assert.Equal(session.PartialResponse, Assert.Single(session.RecoveryCheckpoints).PartialResponse);
    }

    [Fact]
    public async Task A_successful_direct_reply_keeps_the_text_it_streamed_and_the_next_call_clears_it()
    {
        using var box = new Sandbox("partial-cleared");
        var prior = new Session { Project = box.Project, Status = SessionStatus.Complete, Mode = "ask", Request = "What is it?" };
        prior.PartialResponse = "Earlier half answer.";
        var responder = FixtureAdapter.Member(box.Platform, "responder", true, run: invocation =>
        {
            invocation.OnResponseText?.Invoke("The whole answer.");
            return Ok("""{"result":"The whole answer."}""");
        });
        var engine = new RequestEngine(new()
        {
            Project = box.Project, Request = "What is it?", Leader = responder, Members = [responder],
            Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture"),
            AllowCommands = false, AskBeforeWrites = false,
        }, new AgentRegistry(box.Platform, [responder.Adapter]), new ScriptedHost(), new SessionStore(box.Platform.Paths.Sessions), session: prior);
        var session = await engine.RunAsync(default);

        Assert.True(SessionStatusText.IsSuccessful(session.Status), session.Status.ToString());
        // The text the reply streamed is kept: it is the answer, and it is what the screen shows while the call is still running.
        Assert.Equal("The whole answer.", session.PartialResponse);

        // The next call starts with nothing produced, so it does not inherit the answer before it.
        var silent = FixtureAdapter.Member(box.Platform, "responder", true, run: _ => Ok("{\"result\":\"Second answer.\"}"));
        var second = await new RequestEngine(new()
        {
            Project = box.Project, Request = "And again?", Leader = silent, Members = [silent],
            Intent = new(RequestKind.Question, NeededCapability.ReadProject, "Fixture"),
            AllowCommands = false, AskBeforeWrites = false,
        }, new AgentRegistry(box.Platform, [silent.Adapter]), new ScriptedHost(), new SessionStore(box.Platform.Paths.Sessions), session: session).RunAsync(default);
        Assert.Equal("", second.PartialResponse);
    }

    [Fact]
    public void The_continuation_prompt_carries_the_stored_text_verbatim()
    {
        var checkpoint = new RecoveryCheckpoint
        {
            TaskId = "a", Availability = "TemporarilyUnavailable", Reason = "fixture: provider_unavailable", Resumable = true,
            PartialResponse = Redactor.Redact(PartialWithSecret),
        };
        var note = RequestEngine.ContinuationNote(checkpoint);

        Assert.Contains("TEXT ALREADY PRODUCED", note, StringComparison.Ordinal);
        Assert.Contains(checkpoint.PartialResponse, note, StringComparison.Ordinal);
        Assert.Contains("Half an answer", note, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", note, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretToken, note, StringComparison.Ordinal);
    }
}
