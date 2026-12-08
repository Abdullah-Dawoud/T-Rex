using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// The terminal's Full Access request, decided without a terminal. <c>--yes</c> answers routine approval prompts and never grants; the grant
/// needs its own flag, its own printed text, and the documented second opt-in when there is no terminal to ask.
/// </summary>
public sealed class FullAccessRequestTests
{
    [Fact]
    public void Yes_alone_never_yields_an_autonomy_callback()
    {
        // --yes is not an input to this decision at all: a run that only carried --yes arrives as requested: false.
        var yesOnly = FullAccessRequest.Decide(requested: false, acceptedWithoutTerminal: false, blockedReason: "", interactive: false, answer: null);
        Assert.Equal(FullAccessOutcome.NotRequested, yesOnly.Outcome);
        Assert.False(yesOnly.Granted);
        Assert.Null(yesOnly.Autonomy);

        var yesWithSecondOptIn = FullAccessRequest.Decide(requested: false, acceptedWithoutTerminal: true, blockedReason: "", interactive: false, answer: null);
        Assert.Null(yesWithSecondOptIn.Autonomy);
    }

    [Fact]
    public void The_explicit_flag_yields_the_autonomy_callback_only_after_an_explicit_yes()
    {
        var asked = FullAccessRequest.Decide(requested: true, acceptedWithoutTerminal: false, blockedReason: "", interactive: true, answer: null);
        Assert.Equal(FullAccessOutcome.NeedsConfirmation, asked.Outcome);
        Assert.Null(asked.Autonomy);

        var accepted = FullAccessRequest.Decide(requested: true, acceptedWithoutTerminal: false, blockedReason: "", interactive: true, answer: "y");
        Assert.Equal(FullAccessOutcome.Confirmed, accepted.Outcome);
        Assert.NotNull(accepted.Autonomy);
        Assert.True(accepted.Autonomy!());
    }

    [Theory]
    [InlineData("y")]
    [InlineData("Y")]
    [InlineData(" yes ")]
    public void Only_an_explicit_yes_accepts_in_a_terminal(string answer)
    {
        var decision = FullAccessRequest.Decide(requested: true, acceptedWithoutTerminal: false, blockedReason: "", interactive: true, answer: answer);
        Assert.True(decision.Granted);
        Assert.Equal("", decision.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("n")]
    [InlineData("no")]
    [InlineData("maybe")]
    [InlineData("yy")]
    public void Anything_else_in_a_terminal_declines_with_nothing_started(string answer)
    {
        var decision = FullAccessRequest.Decide(requested: true, acceptedWithoutTerminal: false, blockedReason: "", interactive: true, answer: answer);
        Assert.Equal(FullAccessOutcome.Declined, decision.Outcome);
        Assert.False(decision.Granted);
        Assert.Null(decision.Autonomy);
        Assert.Contains("Nothing was started.", decision.Message);
    }

    [Fact]
    public void Redirected_input_refuses_and_names_the_second_opt_in()
    {
        var decision = FullAccessRequest.Decide(requested: true, acceptedWithoutTerminal: false, blockedReason: "", interactive: false, answer: null);
        Assert.Equal(FullAccessOutcome.NeedsSecondOptIn, decision.Outcome);
        Assert.Null(decision.Autonomy);
        Assert.Contains(FullAccessRequest.AcceptFlag, decision.Message);
        Assert.Contains(FullAccessRequest.AcceptVariable, decision.Message);
        Assert.Contains("Nothing was started.", decision.Message);
    }

    [Fact]
    public void Redirected_input_with_the_second_opt_in_accepts()
    {
        var decision = FullAccessRequest.Decide(requested: true, acceptedWithoutTerminal: true, blockedReason: "", interactive: false, answer: null);
        Assert.True(decision.Granted);
        Assert.NotNull(decision.Autonomy);
    }

    [Fact]
    public void A_blocked_configuration_grants_nothing_even_with_the_second_opt_in()
    {
        var blocked = FullAccessPolicy.BlockedReason(new TrexSettings { Approvals = { Mode = ApprovalMode.AskEveryTime } }, safeMode: false, project: null);
        var decision = FullAccessRequest.Decide(requested: true, acceptedWithoutTerminal: true, blockedReason: blocked, interactive: false, answer: "y");
        Assert.Equal(FullAccessOutcome.Blocked, decision.Outcome);
        Assert.Null(decision.Autonomy);
        Assert.Contains("ask every time", decision.Message);
    }

    [Fact]
    public void The_second_opt_in_is_read_from_the_environment_variable()
    {
        Assert.True(FullAccessRequest.AcceptedByEnvironment("1"));
        Assert.True(FullAccessRequest.AcceptedByEnvironment(" true "));
        Assert.True(FullAccessRequest.AcceptedByEnvironment("YES"));
        Assert.False(FullAccessRequest.AcceptedByEnvironment(""));
        Assert.False(FullAccessRequest.AcceptedByEnvironment(null));
        Assert.False(FullAccessRequest.AcceptedByEnvironment("0"));
    }

    [Fact]
    public void The_printed_grant_is_the_core_text()
    {
        // Equality, not a copied string: a wording change in core reaches the terminal's output.
        Assert.Equal(FullAccessPolicy.GrantConfirmation, FullAccessPolicy.GrantText([]));
        var withTools = FullAccessPolicy.GrantText(["blender", "krita"]);
        Assert.Contains(FullAccessPolicy.GrantConfirmation, withTools);
        Assert.Contains("blender, krita", withTools);
        Assert.Contains("not saved", withTools);
    }

    [Fact]
    public void The_grant_text_states_what_the_grant_covers_and_what_stays_confirmations()
    {
        foreach (var sentence in new[] { "change files", "run any command", "network", "payments, credentials and publishing", "own shell" })
            Assert.Contains(sentence, FullAccessPolicy.GrantConfirmation);
        Assert.Contains("Full Access", FullAccessPolicy.GrantBanner);
        Assert.Contains("run only", FullAccessPolicy.GrantBanner);
    }

    [Fact]
    public void The_blocked_reasons_match_the_desktop_switch()
    {
        Assert.Equal("", FullAccessPolicy.BlockedReason(new TrexSettings(), safeMode: false, project: null));
        Assert.Contains("Safe mode", FullAccessPolicy.BlockedReason(new TrexSettings(), safeMode: true, project: null));

        var askEveryTime = new TrexSettings();
        askEveryTime.Approvals.Mode = ApprovalMode.AskEveryTime;
        Assert.Contains("ask every time", FullAccessPolicy.BlockedReason(askEveryTime, safeMode: false, project: null));

        var noWrites = new TrexSettings();
        noWrites.Permissions.WriteProject = false;
        Assert.Contains("Write project files", FullAccessPolicy.BlockedReason(noWrites, safeMode: false, project: null));

        var readOnly = new ProjectProfile { AllowWrites = false };
        Assert.Contains("read-only", FullAccessPolicy.BlockedReason(new TrexSettings(), safeMode: false, readOnly));
    }

    [Fact]
    public void The_run_records_its_grant_where_access_grants_are_recorded()
    {
        var at = DateTimeOffset.UnixEpoch;
        var forCodex = FullAccessRequest.LedgerEvents(["codex", "ollama"], at);
        var codex = Assert.Single(forCodex);
        Assert.Equal("codex", codex.Agent);
        Assert.Equal(NativeAccessLevel.Full, codex.Level);
        Assert.Equal("granted", codex.Action);
        Assert.Equal(NativeAccess.Contract("codex", NativeAccessLevel.Full).Flags, codex.Flags);
        Assert.Equal(FullAccessRequest.RunOnly, codex.Detail);

        // A run with no agent that has levels still records the grant, so the desktop can show it afterwards.
        var withoutLevels = Assert.Single(FullAccessRequest.LedgerEvents(["ollama"], at));
        Assert.Equal(NativeAccessLevel.Full, withoutLevels.Level);
        Assert.Equal(FullAccessRequest.RunOnly, withoutLevels.Detail);
    }
}
