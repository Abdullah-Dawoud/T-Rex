using Trex.Core.Agents;
using Trex.Core.Orchestration;

namespace Trex.Desktop.Ui;

/// <summary>Kinds of agent state shown by the small status dot on a Home agent card.</summary>
public enum AgentDotState { Ready, Unverified, Working, NeedsYou, Failed, Unavailable, Checking }

/// <summary>
/// Maps an agent's readiness and live state to one colored dot and an exact tooltip.
/// Green is only shown after T-Rex has seen the agent read or write in a real run;
/// an installed executable alone is never "verified".
/// </summary>
public static class AgentStatusDot
{
    public sealed record Look(AgentDotState State, string BrushKey, string Tooltip);

    public static Look Map(AgentReadiness readiness, AgentWorkState? live, bool active, bool needsApproval,
        string routeProblem, (bool Read, bool Write) evidence, string failure = "")
    {
        if (needsApproval) return new(AgentDotState.NeedsYou, "AccentBrush", "Waiting for your approval.");
        if (active && live is { } state) return new(AgentDotState.Working, "InfoBrush", state switch
        {
            AgentWorkState.Planning => "Working: planning the request.",
            AgentWorkState.Reviewing => "Working: reviewing results.",
            AgentWorkState.Answering => "Working: answering.",
            _ => "Working on a task.",
        });
        if (live == AgentWorkState.Failed)
            return new(AgentDotState.Failed, "DangerBrush", "Failed in the last run" + (failure.Length > 0 ? ": " + failure : "."));
        return readiness switch
        {
            AgentReadiness.Checking => new(AgentDotState.Checking, "Text3Brush", "Checking installation and sign-in."),
            AgentReadiness.SignInNotChecked => new(AgentDotState.Checking, "Text3Brush", "The sign-in was never checked."),
            AgentReadiness.InstalledAuthRequired => new(AgentDotState.Failed, "DangerBrush", "Sign-in required before this agent can work."),
            AgentReadiness.NotInstalled => new(AgentDotState.Unavailable, "DangerBrush", "Not installed."),
            AgentReadiness.PlatformUnsupported => new(AgentDotState.Unavailable, "DangerBrush", "Not available on this operating system."),
            AgentReadiness.DetectedUnsupported => new(AgentDotState.Unavailable, "DangerBrush", "Installed version is not supported. Update the agent."),
            AgentReadiness.InstalledBroken => new(AgentDotState.Failed, "DangerBrush", "Installed but does not start. Open AI Team to repair it."),
            AgentReadiness.InstalledUnverified => new(AgentDotState.Unverified, "WarningBrush", "Installed; version or sign-in could not be confirmed yet."),
            _ when routeProblem.Length > 0 => new(AgentDotState.Failed, "DangerBrush", "Selected model is unavailable: " + routeProblem),
            _ when evidence.Write => new(AgentDotState.Ready, "SuccessBrush", "Connected and verified: T-Rex saw this agent write files in a real run."),
            _ when evidence.Read => new(AgentDotState.Ready, "SuccessBrush", "Connected and verified: T-Rex saw this agent read the project in a real run."),
            _ => new(AgentDotState.Unverified, "WarningBrush", "Connected. Not verified yet: T-Rex has not seen this agent complete work with the selected model."),
        };
    }
}
