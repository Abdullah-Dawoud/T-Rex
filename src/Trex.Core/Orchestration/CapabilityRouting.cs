using Trex.Core.Agents;
using Trex.Core.Settings;

namespace Trex.Core.Orchestration;

/// <summary>Actions T-Rex may have to ask about.</summary>
public enum ActionKind { ReadFiles, WriteFiles, RunCommands, Browser, ComputerControl, Network, McpTool, ExternalCommunication, Destructive }

/// <summary>When T-Rex asks before an action, for each approval mode.</summary>
public static class ApprovalRules
{
    /// <summary>Always confirmed, in every mode: sending things outside this computer and deleting or overwriting data.</summary>
    public static bool IsSensitive(ActionKind action) => action is ActionKind.ExternalCommunication or ActionKind.Destructive;

    /// <param name="canUndo">True when T-Rex saves a snapshot first, so file changes can be undone.</param>
    public static bool MustAsk(ApprovalMode mode, ActionKind action, bool projectTrusted, bool canUndo)
    {
        if (IsSensitive(action)) return true;
        return mode switch
        {
            ApprovalMode.AskEveryTime => action != ActionKind.ReadFiles,
            // Smart: changes that cannot be undone in a project you have not trusted, and taking over the real mouse and keyboard.
            ApprovalMode.Smart or ApprovalMode.AlwaysApproveSafeWorkspace => action == ActionKind.WriteFiles && !projectTrusted && !canUndo || action == ActionKind.ComputerControl,
            _ => false,
        };
    }

    public static string ModeLabel(ApprovalMode mode) => mode switch
    {
        ApprovalMode.AskEveryTime => "Ask every time",
        ApprovalMode.TrustSession => "Allow enabled actions for this session",
        ApprovalMode.AlwaysApproveSafeWorkspace => "Approve safe workspace changes automatically",
        _ => "Custom rules",
    };

    public static string ModeDescription(ApprovalMode mode) => mode switch
    {
        ApprovalMode.AskEveryTime => "T-Rex asks before every task that changes files, runs commands, uses the browser or controls the computer.",
        ApprovalMode.TrustSession => "Agents may use everything you turned on, without asking, until T-Rex restarts. Payments, sending messages, deleting data, publishing and changing passwords or keys still ask when they go through T-Rex's own tools; a command an agent runs in its own shell does not.",
        ApprovalMode.AlwaysApproveSafeWorkspace => "Automatically approves classified workspace writes in projects you explicitly authorize. Other operations use your scoped rules.",
        _ => "T-Rex uses approved capabilities. Sensitive actions, untrusted writes without an undo snapshot, and tools marked to ask still need approval.",
    };
}

/// <summary>A browser or computer-control tool (an MCP server from an installed skill) that T-Rex can hand to agents.</summary>
public sealed record ToolServer(string SkillId, string Name, ToolServerKind Kind, bool Enabled, McpServerSpec? Spec)
{
    /// <summary>The user set this tool to "ask each time" under Skills: T-Rex asks before its first use in a request (except in Trust this session).</summary>
    public bool AskFirst { get; init; }
    /// <summary>The tool's own manifest lists Windows and no other system, so it is not offered anywhere else.</summary>
    public bool WindowsOnly { get; init; }
}

public enum ToolServerKind { Browser, Computer }

/// <summary>How the user can fix a missing capability or a failure.</summary>
public enum RecoveryKind { Retry, TryAnotherAgent, Regenerate, Continue, EnableBrowser, EnableComputerControl, EnableCommands, AllowFileChanges, EnableNetwork, EnableMcp, ConnectTool, TurnOnTool, OpenAgents, OpenProductionTools, InstallTool }

public sealed record MissingCapability(NeededCapability Need, string Title, string Detail, RecoveryKind Fix, string Argument = "", bool Blocking = true)
{
    public string FixLabel => Fix switch
    {
        RecoveryKind.Continue => "Continue unfinished work",
        RecoveryKind.EnableBrowser => "Enable browser",
        RecoveryKind.EnableComputerControl => "Enable computer control",
        RecoveryKind.EnableCommands => "Allow commands",
        RecoveryKind.AllowFileChanges => "Allow file changes",
        RecoveryKind.EnableNetwork => "Allow network",
        RecoveryKind.EnableMcp => "Allow connected tools",
        RecoveryKind.ConnectTool => "Connect required tool",
        RecoveryKind.TurnOnTool => "Turn it on",
        RecoveryKind.InstallTool => "Install it now",
        RecoveryKind.OpenProductionTools => "Review access",
        RecoveryKind.OpenAgents => "Check agents",
        RecoveryKind.TryAnotherAgent => "Use another agent",
        _ => "Retry",
    };
}

/// <summary>Which agents and tools can do what a request needs, and what is missing.</summary>
public sealed record CapabilityPlan
{
    public IReadOnlyList<MissingCapability> Missing { get; init; } = [];
    /// <summary>Agents that can open a real browser (built in, or through a browser tool T-Rex passes to them).</summary>
    public IReadOnlyList<string> BrowserAgents { get; init; } = [];
    public IReadOnlyList<string> ComputerAgents { get; init; } = [];
    /// <summary>Tool servers to hand to agents for this request.</summary>
    public IReadOnlyList<ToolServer> Tools { get; init; } = [];
    public bool AllowNetwork { get; init; }
    public IEnumerable<MissingCapability> Blocking => Missing.Where(item => item.Blocking);
}

/// <summary>
/// Decides before dispatch which capabilities a request needs and which agents
/// and tools actually have them. A browser or computer task is never sent to an
/// agent that only has project file access.
/// </summary>
public static class CapabilityRouting
{
    internal static bool CanConnectWorkspaceMcp(IAgentAdapter adapter) => adapter is CodexAdapter or AntigravityAdapter;
    /// <summary>Reviewed catalog skills that provide a real browser or computer control.</summary>
    public static readonly IReadOnlyDictionary<string, ToolServerKind> KnownTools = new Dictionary<string, ToolServerKind>(StringComparer.OrdinalIgnoreCase)
    {
        ["playwright-mcp"] = ToolServerKind.Browser,
        ["chrome-devtools-mcp"] = ToolServerKind.Browser,
        ["windows-mcp"] = ToolServerKind.Computer,
        ["munim-computer-use"] = ToolServerKind.Computer,
    };

    /// <summary>The reviewed computer-control tool that runs on every system. Windows-MCP is faster on Windows but runs nowhere else.</summary>
    public const string CrossPlatformComputerTool = "munim-computer-use";

    private static bool RunsHere(ToolServer tool, bool windows) => windows || !tool.WindowsOnly;

    /// <summary>The first reviewed catalog entry of a kind, offered as the one-click connect fix. It is a suggestion for the user, never a requirement.</summary>
    public static string CatalogToolOf(ToolServerKind kind) => KnownTools.Where(pair => pair.Value == kind).Select(pair => pair.Key).FirstOrDefault() ?? "";

    public static bool HasNativeBrowser(TeamMember member) => member.Adapter.Capabilities.Contains(Capability.Browser);

    /// <summary>These agents are handed T-Rex's own tools, which include the browser in the side panel (open, look, click, type, scroll).</summary>
    internal static bool HasPanelBrowser(TeamMember member) => member.Adapter is ClaudeCodeAdapter or CodexAdapter or OpenCodeAdapter;
    public static bool AcceptsMcp(TeamMember member) => true;

    public static CapabilityPlan Plan(RequestIntent intent, IReadOnlyList<TeamMember> members, PermissionSettings permissions, IReadOnlyList<ToolServer> tools, bool windows, bool hostOwnsFileWrites = false)
    {
        var missing = new List<MissingCapability>();
        var usable = tools.Where(tool => tool.Enabled && tool.Spec is not null && permissions.McpTools).ToList();
        var browserTools = usable.Where(tool => tool.Kind == ToolServerKind.Browser).ToList();
        var computerTools = usable.Where(tool => tool.Kind == ToolServerKind.Computer && RunsHere(tool, windows)).ToList();
        var chosen = new List<ToolServer>();
        var browserAgents = new List<string>();
        var computerAgents = new List<string>();

        if (intent.Has(NeededCapability.EditProject) && intent.Kind == RequestKind.Build)
        {
            if (!permissions.WriteProject)
                missing.Add(new(NeededCapability.EditProject, "Changing files is turned off", "This request changes project files, but 'Write project files' is off in your permissions.", RecoveryKind.AllowFileChanges));
            else if (!hostOwnsFileWrites && !members.Any(member => member.CanWrite))
                missing.Add(members.FirstOrDefault(member => !member.ModelUsesTools) is { } textOnly
                    ? new(NeededCapability.EditProject, "This model cannot change files",
                        $"{textOnly.Name}'s model {textOnly.Model ?? "(Auto)"} has no tool support, so it can only answer with text. Choose a model with tool support, such as qwen2.5-coder, or add another agent.", RecoveryKind.OpenAgents)
                    : new(NeededCapability.EditProject, "No agent may change files", "None of the selected agents is allowed to edit files. Turn on 'Can change files' for one of them.", RecoveryKind.OpenAgents));
        }
        if (intent.Has(NeededCapability.RunShell) && intent.Kind == RequestKind.Build && !permissions.RunCommands)
            missing.Add(new(NeededCapability.RunShell, "Running commands is turned off", "This request needs to run commands (for example tests or a local server), but 'Run commands' is off.", RecoveryKind.EnableCommands, Blocking: false));

        if (intent.Wants(NeededCapability.Browser))
        {
            if (!permissions.Browser)
                missing.Add(new(NeededCapability.Browser, "Browser use is turned off", "This request needs a real browser (to open and use a page), but 'Browser' is off in your permissions.", RecoveryKind.EnableBrowser, Blocking: intent.Has(NeededCapability.Browser)));
            else
            {
                browserAgents.AddRange(members.Where(member => HasNativeBrowser(member)).Select(member => member.Id));
                if (browserTools.Count > 0)
                {
                    // Every registered, enabled and permitted browser tool is offered; none is singled out.
                    var takers = members.Where(AcceptsMcp).ToList();
                    if (takers.Count > 0) { chosen.AddRange(browserTools); browserAgents.AddRange(takers.Select(member => member.Id)); }
                }
                if (browserAgents.Count == 0)
                {
                    var installed = tools.FirstOrDefault(tool => tool.Kind == ToolServerKind.Browser);
                    missing.Add(!permissions.McpTools && installed is not null
                        ? new(NeededCapability.Browser, "Connected tools are turned off", "A browser tool is installed, but 'MCP tools' is off in your permissions.", RecoveryKind.EnableMcp, Blocking: intent.Has(NeededCapability.Browser))
                        : installed is { Enabled: false }
                            ? new(NeededCapability.Browser, $"{installed.Name} is turned off", "Turn it on so agents can open and use pages in a real browser.", RecoveryKind.TurnOnTool, installed.SkillId, intent.Has(NeededCapability.Browser))
                            : new(NeededCapability.Browser, "No browser tool is connected", "Connect a browser tool so agents can open pages, click and type in a real browser.", RecoveryKind.ConnectTool, CatalogToolOf(ToolServerKind.Browser), intent.Has(NeededCapability.Browser)));
                }
            }
        }

        if (intent.Wants(NeededCapability.ComputerControl))
        {
            var required = intent.Has(NeededCapability.ComputerControl) && browserAgents.Count == 0;
            if (!permissions.ComputerControl)
                missing.Add(new(NeededCapability.ComputerControl, "Computer control is turned off", "Agents can use the mouse and keyboard only when 'Computer control' is on. You can take over or stop at any time.", RecoveryKind.EnableComputerControl, Blocking: required));
            else if (!intent.Has(NeededCapability.ComputerControl) && members.Any(HasPanelBrowser))
            {
                // Nothing is forced on the agent: it works in T-Rex's own browser and terminal, and takes over the screen only when the request
                // names the desktop itself. The computer-control tool stays connected for the person to turn on when they want it.
            }
            else if (computerTools.Count > 0 && members.Any(AcceptsMcp))
            {
                chosen.AddRange(computerTools);
                computerAgents.AddRange(members.Where(AcceptsMcp).Select(member => member.Id));
            }
            else
            {
                var installed = tools.FirstOrDefault(tool => tool.Kind == ToolServerKind.Computer && RunsHere(tool, windows));
                missing.Add(installed is { Enabled: false }
                    ? new(NeededCapability.ComputerControl, $"{installed.Name} is turned off", "Turn it on so agents can see the screen and use the mouse and keyboard.", RecoveryKind.TurnOnTool, installed.SkillId, required)
                    : new(NeededCapability.ComputerControl, "No computer-control tool is connected", "Connect a computer-control tool so agents can see the screen, click and type.", RecoveryKind.ConnectTool,
                        windows ? CatalogToolOf(ToolServerKind.Computer) : CrossPlatformComputerTool, required));
            }
        }

        // The network switch is the person's: no word of a request turns it on or off for the agent.
        var network = permissions.Network;
        if (intent.Has(NeededCapability.ExternalNetwork) && !permissions.Network)
            missing.Add(new(NeededCapability.ExternalNetwork, "Network use is turned off", "This request needs the internet, but 'Network' is off in your permissions.", RecoveryKind.EnableNetwork, Blocking: false));
        if (intent.Has(NeededCapability.Mcp) && !permissions.McpTools)
            missing.Add(new(NeededCapability.Mcp, "Connected tools are turned off", "This request mentions a program T-Rex reaches through a connected tool, but 'MCP tools' is off.", RecoveryKind.EnableMcp, Blocking: false));

        return new CapabilityPlan
        {
            Missing = missing, BrowserAgents = browserAgents.Distinct().ToList(), ComputerAgents = computerAgents.Distinct().ToList(),
            Tools = chosen, AllowNetwork = network,
        };
    }

    /// <summary>One line per member for the leader: what it can actually do in this request.</summary>
    public static string Abilities(TeamMember member, CapabilityPlan plan, bool commands)
    {
        var parts = new List<string> { member.CanWrite ? "can read and edit project files" : member.CanReadFiles ? "can read project files but must not edit them" : "text only: cannot open or edit files; give it self-contained questions" };
        if (member.CanReadFiles && commands && member.Adapter.Capabilities.Contains(Capability.RunCommands)) parts.Add("can run commands");
        if (member.CanReadFiles && !member.Adapter.FollowsPlanningProtocol) parts.Add("small local model: give it one small, clearly described task");
        if (plan.BrowserAgents.Contains(member.Id)) parts.Add(HasNativeBrowser(member) ? "has a built-in browser" : "can open and use pages in a real browser (through a browser tool)");
        if (plan.ComputerAgents.Contains(member.Id)) parts.Add("can see the screen and use the mouse and keyboard (through a computer-control tool)");
        return string.Join("; ", parts);
    }
}
