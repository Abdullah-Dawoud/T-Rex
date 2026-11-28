namespace Trex.Core.Agents;

/// <summary>
/// What T-Rex can honestly do about an agent's sub-agents. Sub-agents are always the agent's own feature
/// (provider- or CLI-native); T-Rex never spawns them. It can only pass the switches the CLI documents,
/// and every capability below is true only when such a switch exists.
/// </summary>
public sealed record SubagentSupport(bool Native, bool CanDisable, bool CanLimit, bool CanChooseModel, string Control)
{
    /// <summary>No documented switch: T-Rex neither starts, limits nor counts this agent's sub-agents.</summary>
    public static readonly SubagentSupport NotControllable = new(false, false, false, false,
        "This agent has no sub-agent setting that T-Rex can control. T-Rex does not start sub-agents for it.");
}

/// <summary>A user's sub-agent choice for one agent. Defaults keep the agent's own behavior.</summary>
public sealed record SubagentPolicy(bool Enabled = true, int Max = 0);
