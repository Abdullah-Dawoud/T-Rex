namespace Trex.Core.Orchestration;

/// <summary>Where in a request an approval waits. Dispatch and invocation approvals pause the timing clock differently.</summary>
public enum ApprovalStage { Request, Dispatch, Invocation }

/// <summary>Every user approval a request needs goes through this one component.</summary>
public interface IApprovalCoordinator
{
    int PendingInvocation { get; }
    int PendingDispatch { get; }
    Task<ApprovalDecision> RequestAsync(ApprovalRequest request, CancellationToken cancellationToken, ApprovalStage stage = ApprovalStage.Invocation);
}

/// <summary>
/// Sends approvals to the host and tracks how many are waiting, so the engine can show the request as waiting for the user.
/// It owns no policy: what is allowed without asking is decided by <see cref="HostApprovalPolicy"/> in the host.
/// </summary>
public sealed class ApprovalCoordinator(IEngineHost host, Action pendingChanged) : IApprovalCoordinator
{
    private int _invocation, _dispatch;
    public int PendingInvocation => Volatile.Read(ref _invocation);
    public int PendingDispatch => Volatile.Read(ref _dispatch);

    public static bool Allows(ApprovalDecision decision) => decision is ApprovalDecision.Allow or ApprovalDecision.AllowAndTrust or ApprovalDecision.AllowForSession;

    /// <summary>
    /// A decision a host reported, kept only when it is one of this enum's own values. A number that is not (a value written by another build, a
    /// field that was never set) is a refusal, never consent: the enum's first value is Allow, so an unset decision would otherwise allow the work.
    /// </summary>
    internal static ApprovalDecision FromHost(ApprovalDecision decision) => Enum.IsDefined(decision) ? decision : Refuse("host", (int)decision);

    /// <summary>A decision read back from storage as a number, with the same rule.</summary>
    internal static ApprovalDecision FromStored(int stored) => FromHost((ApprovalDecision)stored);

    /// <summary>A decision read back from storage as text, with the same rule. Text that is not one of the names is a refusal.</summary>
    internal static ApprovalDecision FromStored(string? stored) =>
        Enum.TryParse<ApprovalDecision>(stored, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : Refuse("stored text", stored is { Length: <= 32 } ? stored : "");

    private static ApprovalDecision Refuse(string source, object value)
    {
        Trex.Core.Runtime.Background.Log?.Write("approval_decision_unrecognised", new { source, value });
        return ApprovalDecision.Deny;
    }

    public async Task<ApprovalDecision> RequestAsync(ApprovalRequest request, CancellationToken cancellationToken, ApprovalStage stage = ApprovalStage.Invocation)
    {
        Count(stage, +1);
        // Every approval an engine asks for passes here, so a host that reports an unknown decision cannot hand the work a yes.
        try { return FromHost(await host.RequestApprovalAsync(request, cancellationToken).ConfigureAwait(false)); }
        finally { Count(stage, -1); }
    }

    private void Count(ApprovalStage stage, int delta)
    {
        if (stage == ApprovalStage.Request) return;
        if (stage == ApprovalStage.Dispatch) Interlocked.Add(ref _dispatch, delta);
        else Interlocked.Add(ref _invocation, delta);
        pendingChanged();
    }
}

/// <summary>What a host may allow without asking. One rule for the desktop app and tests.</summary>
public static class HostApprovalPolicy
{
    public enum Outcome { Ask, CoreProgram, InternalReversible, FullAccess, WorkspacePolicy, SavedGrant }

    /// <param name="askEveryTime">The user saved an "ask every time" rule that matches. It always wins.</param>
    /// <param name="fullAccess">Full Access is on, or the folder is trusted.</param>
    /// <param name="corePrograms">Installed core programs with the executable hash recorded at install.</param>
    public static Outcome Decide(ApprovalRequest request, bool askEveryTime, bool fullAccess, bool safeWorkspace, bool savedGrant,
        IEnumerable<Connections.CoreProgram> corePrograms)
    {
        if (askEveryTime) return Outcome.Ask;
        // A core program is the exact installed executable with its recorded hash, never a name.
        if (request.ExecutablePath.Length > 0 && ExecutionAccess.IsCoreProgram(request.ExecutablePath, corePrograms)) return Outcome.CoreProgram;
        // Reversible work inside the project runs without a prompt. Only external, irreversible and financial actions are asked about.
        if (!request.NeedsPrompt) return Outcome.InternalReversible;
        // Full Access and trusted folders cover routine work only. Execution, network, sensitive, destructive, financial,
        // external and unclassified requests always ask.
        if (FullAccessPolicy.For(fullAccess).AutoApproves(request)) return Outcome.FullAccess;
        if (safeWorkspace) return Outcome.WorkspacePolicy;
        return savedGrant ? Outcome.SavedGrant : Outcome.Ask;
    }
}
