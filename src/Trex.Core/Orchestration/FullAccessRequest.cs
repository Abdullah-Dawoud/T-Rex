using Trex.Core.Agents;

namespace Trex.Core.Orchestration;

/// <summary>How one terminal run's request for Full Access ended. Every outcome is decided before a session or an agent starts.</summary>
public enum FullAccessOutcome
{
    /// <summary>Full Access was not asked for: the run keeps exactly the permissions the user's settings give it.</summary>
    NotRequested,
    /// <summary>Full Access cannot be given in this configuration (safe mode, ask every time, writes off, read-only project).</summary>
    Blocked,
    /// <summary>The grant text must be printed and the user asked once, in a terminal.</summary>
    NeedsConfirmation,
    /// <summary>There is no terminal to ask, so the run needs the documented second opt-in.</summary>
    NeedsSecondOptIn,
    /// <summary>The user accepted, or the second opt-in was given where no terminal can ask.</summary>
    Confirmed,
    /// <summary>The user answered anything other than an explicit yes.</summary>
    Declined,
}

/// <summary>The decision for one terminal run: whether it may hand a Full Access grant to the engine, and what to say when it may not.</summary>
public sealed record FullAccessDecision(FullAccessOutcome Outcome, string Message)
{
    /// <summary>True only for an accepted request. No other outcome grants anything.</summary>
    public bool Granted => Outcome == FullAccessOutcome.Confirmed;

    /// <summary>
    /// The autonomy callback the run passes to TrexCore.CreateRequest. Null unless Full Access was accepted for this run, so a run with
    /// <c>--yes</c> and nothing else can never raise its own permissions.
    /// </summary>
    public Func<bool>? Autonomy => Granted ? static () => true : null;
}

/// <summary>
/// The terminal's Full Access request: its own flag, its own consent, and never implied by <c>--yes</c>. The decision is a pure function of the
/// parsed flags, the reason Full Access is unavailable (if any) and the answer typed at the confirmation, so every branch is testable without a
/// terminal. <c>--yes</c> answers routine approval prompts and nothing else.
/// </summary>
public static class FullAccessRequest
{
    /// <summary>The flag that asks for Full Access for one run.</summary>
    public const string Flag = "--full-access";

    /// <summary>The second opt-in a run without a terminal needs. It never grants anything on its own.</summary>
    public const string AcceptFlag = "--accept-full-access";

    /// <summary>The documented environment variable that stands in for <see cref="AcceptFlag"/>.</summary>
    public const string AcceptVariable = "TREX_FULL_ACCESS_ACCEPT";

    /// <summary>The question asked once, after the grant text, when a terminal is there to answer it.</summary>
    public const string ConfirmationPrompt = "Enable Full Access for this run? [y/N] ";

    /// <summary>What the access ledger says about a grant that belongs to one run: it ends with the run and is never saved.</summary>
    public const string RunOnly = "Terminal Full Access for this run only. It ends when the run ends and is not saved.";

    /// <summary>True when <paramref name="value"/> is the second opt-in given through the environment variable.</summary>
    public static bool AcceptedByEnvironment(string? value) =>
        value?.Trim().ToLowerInvariant() is "1" or "true" or "yes";

    /// <summary>
    /// The whole flag-to-grant decision. <paramref name="answer"/> is null when no answer has been read yet: with a terminal that means
    /// "ask", without one it means the second opt-in decides. An answer that is not an explicit yes declines.
    /// </summary>
    /// <param name="requested">The run asked for Full Access (<see cref="Flag"/>).</param>
    /// <param name="acceptedWithoutTerminal">The second opt-in (<see cref="AcceptFlag"/> or <see cref="AcceptVariable"/>) was given.</param>
    /// <param name="blockedReason">Why Full Access cannot be given here, from <see cref="FullAccessPolicy.BlockedReason"/>; empty when it can.</param>
    /// <param name="interactive">Standard input is a terminal, so a question can be asked.</param>
    /// <param name="answer">What the user typed at <see cref="ConfirmationPrompt"/>.</param>
    public static FullAccessDecision Decide(bool requested, bool acceptedWithoutTerminal, string blockedReason, bool interactive, string? answer)
    {
        // --yes and every other flag reach here as requested: false. Full Access is only ever its own request.
        if (!requested) return new(FullAccessOutcome.NotRequested, "");
        if (blockedReason.Length > 0) return new(FullAccessOutcome.Blocked, blockedReason + " Nothing was started.");
        if (!interactive)
            return acceptedWithoutTerminal
                ? new(FullAccessOutcome.Confirmed, "")
                : new(FullAccessOutcome.NeedsSecondOptIn,
                    "Full Access needs an explicit answer and there is no terminal here to ask. Nothing was started. "
                    + $"Add {AcceptFlag} to the command, or set {AcceptVariable}=1, to accept Full Access for this run without a question.");
        if (answer is null) return new(FullAccessOutcome.NeedsConfirmation, "");
        return answer.Trim().ToLowerInvariant() is "y" or "yes"
            ? new(FullAccessOutcome.Confirmed, "")
            : new(FullAccessOutcome.Declined, "Full Access was not confirmed. Nothing was started.");
    }

    /// <summary>
    /// What a terminal Full Access run records in the access ledger: one entry per agent that runs at its Full level, or one entry for the run
    /// when no agent has levels. Every entry says the grant ends with the run, so a reader never takes it for a saved setting.
    /// </summary>
    public static IReadOnlyList<NativeAccessEvent> LedgerEvents(IEnumerable<string> agentIds, DateTimeOffset at)
    {
        var events = agentIds.Where(NativeAccess.Supports).Select(id => id.ToLowerInvariant()).Distinct(StringComparer.Ordinal)
            .Select(id => new NativeAccessEvent(id, NativeAccessLevel.Full, "granted", NativeAccess.Contract(id, NativeAccessLevel.Full).Flags, at, RunOnly))
            .ToList();
        if (events.Count == 0) events.Add(new("full-access", NativeAccessLevel.Full, "granted", [], at, RunOnly));
        return events;
    }
}
