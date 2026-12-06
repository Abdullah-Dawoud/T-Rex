namespace Trex.Core.Orchestration;

/// <summary>
/// Everything Full Access can change. This list is the whole definition: a call site asks <see cref="FullAccessPolicy.Allows"/>
/// for one of these effects and never tests the switch itself. Selection (who decides the team, skills and tools) is not in this list on purpose.
/// </summary>
public enum AccessEffect
{
    /// <summary>Host approvals classified as routine (reading, project file changes, declared task access) are allowed without a question.</summary>
    RoutineApprovals,
    /// <summary>Provider shell commands run in every phase and role, as far as the user's own "Run commands" setting allows.</summary>
    ShellCommands,
    /// <summary>The grant is passed to a provider that has its own sandboxed workspace mode (for example Antigravity).</summary>
    NativeWorkspaceMode,
    /// <summary>A production runtime (for example a media or 3D program) installed through T-Rex runs without a per-project grant.</summary>
    ProductionRuntimes,
    /// <summary>A skill that asks for capability consent is supplied without a dialog.</summary>
    SkillConsent,
    /// <summary>Items inside T-Rex's own catalog (skills, production tools, runtimes, managed packages, integrations) install and turn on without a prompt.</summary>
    CatalogInstalls,
    /// <summary>
    /// Chat, questions, plans, planning and review calls get the same files, shell, network and tool servers as a build, and every native agent
    /// runs at its Full access level. The user's own Write project, Run commands and tool-server switches do not narrow a Full Access request.
    /// </summary>
    SameToolsEveryCall,
}

/// <summary>
/// Full Access: how far execution may go. It is one switch with the enumerated <see cref="Effects"/> and nothing else.
/// It never widens selection (that is Auto's axis). It turns on shell, project writes, tool servers, the control bridge and production tools
/// without further switches. Payments, credentials and publishing keep their own approval for calls through T-Rex's own tools; a native agent's
/// own shell is outside it (see NativeAccess.ManagedToolsOnly).
/// </summary>
public sealed record FullAccessPolicy(bool Granted)
{
    public static FullAccessPolicy Off { get; } = new(false);
    public static FullAccessPolicy On { get; } = new(true);
    public static FullAccessPolicy For(bool granted) => granted ? On : Off;

    /// <summary>The one-sentence explanation shown beside the switch.</summary>
    public const string Explanation = "Full Access lets your agents work at their full ability: project changes, any shell command, connected tools, the T-Rex control bridge, production tools and installs from T-Rex's own catalog, in every chat, question, plan and build. It never decides which team, skills or tools are used. Payments, credentials and publishing still ask when they go through T-Rex's own tools; a command an agent runs in its own shell does not.";

    public static IReadOnlyList<AccessEffect> Effects { get; } = Enum.GetValues<AccessEffect>();

    public static string Describe(AccessEffect effect) => effect switch
    {
        AccessEffect.RoutineApprovals => "Routine approvals are allowed without a question.",
        AccessEffect.ShellCommands => "Provider shell commands run in every phase, any command.",
        AccessEffect.NativeWorkspaceMode => "The grant is passed to providers that have a sandboxed workspace mode.",
        AccessEffect.ProductionRuntimes => "Installed production runtimes run without a per-project grant.",
        AccessEffect.SkillConsent => "Skills that ask for consent are supplied without a dialog.",
        AccessEffect.SameToolsEveryCall => "Every call gets the same files, shell and tools as a build, and native agents run at Full access.",
        _ => "T-Rex catalog items install and turn on without a prompt.",
    };

    /// <summary>True only when Full Access is on. Every effect needs the grant; none is implied by anything else.</summary>
    public bool Allows(AccessEffect effect) => Granted && Effects.Contains(effect);

    /// <summary>A host approval request may be allowed without a question: only routine ones, and only with the grant.</summary>
    public bool AutoApproves(ApprovalRequest request) => Allows(AccessEffect.RoutineApprovals) && request.Routine;
}

/// <summary>The two independent axes. Auto decides who chooses the team, skills and tools; Full Access decides how far execution may go.</summary>
public enum SelectionAuthority { User, System }

public sealed record AccessAxes(bool Auto, bool FullAccess)
{
    public const string AutoExplanation = "Auto lets T-Rex choose the team, skills and tools from the planning model's plan; Manual leaves those choices to you. It never widens what agents may do.";

    /// <summary>Who decides the team, the skills and the tools. Depends on Auto only.</summary>
    public SelectionAuthority Selection => Auto ? SelectionAuthority.System : SelectionAuthority.User;

    /// <summary>How far execution may go. Depends on Full Access only.</summary>
    public FullAccessPolicy Execution => FullAccessPolicy.For(FullAccess);
}
