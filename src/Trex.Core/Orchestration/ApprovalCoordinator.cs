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

    public async Task<ApprovalDecision> RequestAsync(ApprovalRequest request, CancellationToken cancellationToken, ApprovalStage stage = ApprovalStage.Invocation)
    {
        Count(stage, +1);
        try { return await host.RequestApprovalAsync(request, cancellationToken).ConfigureAwait(false); }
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
