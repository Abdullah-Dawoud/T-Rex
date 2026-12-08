using Trex.Core.Settings;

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

    /// <summary>
    /// What a Full Access grant gives, in the words every surface shows. The desktop confirmation and the terminal's printed grant read this
    /// one string, so a wording change reaches both. It must match <see cref="Effects"/> and Trex.Core.Agents.NativeAccess.Effective: native
    /// agents run at their Full level, and T-Rex's own confirmations cover only its own tools.
    /// </summary>
    /// <summary>
    /// The consequence list for one grant, in the words every surface uses: what Full Access turns on, and which agents run at their own Full
    /// level with their checks off. The trust prompt, the confirmation and the sentence beside the switch all read this one string, so a person
    /// arriving through any door hears the same things. A new entry point inherits the words by reading it, not by remembering to copy them.
    /// </summary>
    public const string GrantConsequences =
        "Agents may change files, run any command or script and use the network without asking, in every chat, question, plan and build. "
        + "Codex, Claude Code, Gemini CLI and Antigravity run at their Full level, with their own sandbox or permission checks off.";

    public const string GrantConfirmation = GrantConsequences + " "
        + "T-Rex's separate confirmations for payments, credentials and publishing cover only what goes through T-Rex's own tools; a command an agent runs in its own shell does not pass through them. "
        + "Provider rules still apply. Turning Full Access off stops new managed writes in requests that started with this grant. Already-running native processes keep their permissions until they stop.";

    /// <summary>The one-line banner a run with the grant prints first, so the scrollback shows it.</summary>
    public const string GrantBanner =
        "Full Access: on for this run only. Agents may change files, run any command or script and use the network without asking; "
        + "T-Rex's own confirmations still cover payments, credentials and publishing that go through its tools.";

    /// <summary>
    /// The grant text a terminal prints: the shared confirmation, plus the production tools this run adds when it adds any. Those grants widen
    /// what the run may use, so the text names them, and they last for this run only.
    /// </summary>
    public static string GrantText(IReadOnlyList<string> productionTools) =>
        productionTools.Count == 0 ? GrantConfirmation
        : GrantConfirmation + "\n\nThis run may also use these production tools without a per-project grant: "
            + string.Join(", ", productionTools) + ". That grant lasts for this run only and is not saved to the project.";

    /// <summary>
    /// Why Full Access cannot be given in this configuration, in plain words. Empty when it can. The desktop switch and the terminal read the
    /// same reasons, so neither can grant what the other refuses.
    /// </summary>
    public static string BlockedReason(TrexSettings settings, bool safeMode, ProjectProfile? project) =>
        safeMode ? "Safe mode is on. Restart T-Rex normally to use Full Access."
        : settings.Approvals.Mode == ApprovalMode.AskEveryTime ? "Approvals are set to ask every time, and Full Access means not asking. Choose another approval option in Permissions to use Full Access."
        : !settings.Permissions.WriteProject ? "Project file changes are turned off in Permissions. Turn on \"Write project files\" first."
        : project is { AllowWrites: false } ? "This project is read-only. Allow file changes for the project first."
        : "";

    /// <summary>The one-sentence explanation shown beside the switch.</summary>
    public const string Explanation = "Full Access: the AI can change files, run commands and use the internet here without asking, and it turns on connected tools, the T-Rex control bridge, production tools and installs from T-Rex's own catalog. It never decides which team, skills or tools are chosen. Payments, passwords and publishing still ask when they go through T-Rex's own tools.";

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
    public const string AutoExplanation = "Who works on this request: Auto lets T-Rex choose the team, skills and tools; Manual leaves those choices to you. It never widens what agents may do.";

    /// <summary>Who decides the team, the skills and the tools. Depends on Auto only.</summary>
    public SelectionAuthority Selection => Auto ? SelectionAuthority.System : SelectionAuthority.User;

    /// <summary>How far execution may go. Depends on Full Access only.</summary>
    public FullAccessPolicy Execution => FullAccessPolicy.For(FullAccess);
}
