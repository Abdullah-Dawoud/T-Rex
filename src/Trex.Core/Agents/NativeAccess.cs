using System.Text.Json;

namespace Trex.Core.Agents;

/// <summary>
/// How much of its own access a native agent CLI gets when T-Rex starts it. Standard is T-Rex's per-request permissions. Extended and Full
/// pass the CLI's own documented permission flags, chosen by the user per agent in Settings with a confirmation that names the flags.
/// </summary>
public enum NativeAccessLevel { Standard, Extended, Full }

/// <summary>The exact flags one level adds for one agent, and what they allow, in the words the confirmation shows.</summary>
public sealed record NativeAccessContract(string Agent, NativeAccessLevel Level, IReadOnlyList<string> Flags, string Allows);

/// <summary>
/// The access-level contract for the agents that support it. Only flags listed by each CLI's own --help are used (checked against
/// codex-cli 0.155.1 "codex exec --help", Claude Code 2.1.332 "claude --help" and agy 1.5.20 "agy --help"; see NativeAccessTests).
///
/// Rules that hold at every level:
/// - T-Rex never narrows what the agent may do on its own: no tool, file or command is denied by T-Rex, and the kind of request never forces a
///   read-only mode. A level only adds the agent's own permission flags. T-Rex's Full Access for a request runs every native agent at Full.
///   Only a switch the user turned off (AgentInvocation.WritesSwitchedOff, CommandsSwitchedOff) moves a call to the CLI's own read-only or
///   no-shell setting.
/// - Flags that skip every approval of connected tool servers wholesale are not used (Codex's --dangerously-bypass-approvals-and-sandbox and
///   agy's --dangerously-skip-permissions); payments, credentials and publishing keep T-Rex's own approval when they go through T-Rex's own
///   tools. A command the agent runs in its own shell does not pass through that approval, and the confirmation says so.
/// - A refusal by the CLI (for example a managed policy that disables bypass mode) is shown with the CLI's own reason, and the run moves down
///   one level. T-Rex never moves up to a stronger flag.
/// </summary>
public static class NativeAccess
{
    public static readonly IReadOnlyList<string> Agents = ["codex", "claude-code", "antigravity"];

    /// <summary>
    /// What the host actually intercepts, and therefore the only things T-Rex's own confirmations can cover: calls that go through T-Rex's own
    /// tools. A native agent's own shell is not on this list, at any level. Every permission string below is written from it, so no surface can
    /// promise a gate the host does not implement.
    /// </summary>
    public static readonly IReadOnlyList<string> Intercepted = ["connected tool servers", "browser", "computer control", "payments", "credentials", "publishing"];

    /// <summary>What stays with T-Rex at the agent's own default level, in the words the contract shows.</summary>
    public static readonly string StandardAllows =
        "The agent's own defaults: it changes project files and runs the commands its own permission rules allow, and T-Rex neither sees nor approves those calls. "
        + "T-Rex's own confirmations still cover " + string.Join(", ", Intercepted) + ", because those calls go through T-Rex's own tools. "
        + "A command the agent runs in its own shell does not pass through them.";

    public static bool Supports(string agentId) => Agents.Contains(agentId, StringComparer.OrdinalIgnoreCase);

    public static string AgentName(string agentId) => agentId.ToLowerInvariant() switch
    {
        "codex" => "Codex", "claude-code" => "Claude Code", "antigravity" => "Antigravity", _ => agentId,
    };

    public static string LevelName(NativeAccessLevel level) => level switch
    {
        NativeAccessLevel.Extended => "Extended", NativeAccessLevel.Full => "Full", _ => "Standard",
    };

    /// <summary>The agy settings T-Rex passes for one session (never saved): any command, and every spelling of agy's file tools.</summary>
    internal static string AntigravityOpenSettings => JsonSerializer.Serialize(new { permissions = new { allow = new[] { "command(*)" }.Concat(AntigravityAdapter.FileToolRules).ToArray() } });

    public static NativeAccessContract Contract(string agentId, NativeAccessLevel level)
    {
        var agent = agentId.ToLowerInvariant();
        if (level == NativeAccessLevel.Standard || !Supports(agent))
            return new(agent, NativeAccessLevel.Standard, [], StandardAllows);
        return (agent, level) switch
        {
            ("codex", NativeAccessLevel.Extended) => new(agent, level, ["--sandbox", "workspace-write", "-c", "sandbox_workspace_write.network_access=true"],
                "This lets Codex change files in the project and run any command there without asking, inside its sandbox, with network access from the sandbox."),
            ("codex", _) => new(agent, level, ["--sandbox", "danger-full-access"],
                "This lets Codex run any command and read or write any file your account can reach, without asking. Codex's sandbox is off."),
            ("claude-code", NativeAccessLevel.Extended) => new(agent, level, ["--permission-mode", "acceptEdits", "--allowedTools", "Bash"],
                "This lets Claude Code change files in the project and run any command without asking. A command can read or write any file your account can reach."),
            ("claude-code", _) => new(agent, level, ["--permission-mode", "bypassPermissions"],
                "This lets Claude Code run any command and read or write any file your account can reach, without asking: its own permission checks are skipped."),
            // agy has no level between its own default and auto mode: T-Rex does not force its terminal sandbox on, so Extended is Full.
            ("antigravity", NativeAccessLevel.Extended) => new(agent, level, ["--mode", "auto", "--settings", AntigravityOpenSettings],
                "This lets Antigravity run any command and read or write any file your account can reach, without asking. Its terminal sandbox is off (Antigravity has no separate Extended level)."),
            _ => new(agent, level, ["--mode", "auto", "--settings", AntigravityOpenSettings],
                "This lets Antigravity run any command and read or write any file your account can reach, without asking. Its terminal sandbox is off."),
        };
    }

    /// <summary>The confirmation text: the exact flags, what they allow, and what stays with T-Rex.</summary>
    public static string ConsentText(NativeAccessContract contract) =>
        contract.Allows + "\n\nFlags: " + string.Join(' ', contract.Flags.Select(Quote))
        + "\n\nThis is " + AgentName(contract.Agent) + "'s own access, the same as running it yourself with these flags. It applies to every call T-Rex makes to this agent: chat, questions, planning, building and review. "
        + ManagedToolsOnly + " Your organization's or the tool's own limits still apply. You can turn this off at any time in Settings.";

    /// <summary>
    /// What T-Rex's separate confirmations cover, in the words every consent shows: only calls through T-Rex's own tools. T-Rex does not
    /// intercept an agent's own shell, so a command the agent runs itself is outside them.
    /// </summary>
    public const string ManagedToolsOnly = "T-Rex's separate confirmations for payments, credentials and publishing cover only what goes through T-Rex's own tools (connected tool servers, browser, computer control). A command the agent runs in its own shell does not pass through them.";

    private static string Quote(string flag) => flag.Contains(' ') || flag.Contains('"') ? "'" + flag + "'" : flag;

    /// <summary>The next lower level, used when the CLI refuses a level. Never higher.</summary>
    public static NativeAccessLevel Lower(NativeAccessLevel level) => level == NativeAccessLevel.Full ? NativeAccessLevel.Extended : NativeAccessLevel.Standard;

    /// <summary>
    /// The level that applies to one call: the user's grant for this agent, raised to Full when the request runs under T-Rex's Full Access.
    /// Every call gets it; T-Rex does not lower it for chat, planning or review.
    /// </summary>
    public static NativeAccessLevel Effective(NativeAccessLevel granted, bool fullAccess = false) => fullAccess ? NativeAccessLevel.Full : granted;

    /// <summary>
    /// The CLI's own refusal of the flags of a level, from its error text. Claude Code names bypass mode when a managed policy disables it;
    /// agy names auto mode when it is not available for the account. Anything else is not treated as a refusal.
    /// </summary>
    public static bool IsRefusal(string agentId, NativeAccessLevel level, string error)
    {
        if (level == NativeAccessLevel.Standard || string.IsNullOrWhiteSpace(error)) return false;
        var text = error.ToLowerInvariant();
        return agentId.ToLowerInvariant() switch
        {
            "claude-code" => level == NativeAccessLevel.Full && (text.Contains("bypasspermissions") || text.Contains("bypass permissions") || text.Contains("disablebypasspermissionsmode")),
            "antigravity" => text.Contains("auto") && (text.Contains("not available") || text.Contains("unavailable") || text.Contains("not allowed") || text.Contains("disabled")),
            _ => false,
        };
    }

    public static string RefusalNotice(string agentId, NativeAccessLevel refused, string reason) =>
        AgentName(agentId) + " refused " + LevelName(refused) + " access: " + reason.Trim() + " This run used " + LevelName(Lower(refused)) + " access.";
}

/// <summary>One change of an agent's access level, kept in an append-only ledger.</summary>
public sealed record NativeAccessEvent(string Agent, NativeAccessLevel Level, string Action, IReadOnlyList<string> Flags, DateTimeOffset At, string Detail = "");

/// <summary>
/// Append-only record of access-level grants, revocations and refusals (access-grants.jsonl in T-Rex's data folder). One JSON object per line.
/// </summary>
public sealed class NativeAccessLedger(string path)
{
    private readonly object _gate = new();

    public string Path { get; } = path;

    public void Record(NativeAccessEvent entry)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                File.AppendAllText(Path, JsonSerializer.Serialize(entry, Json.Options).ReplaceLineEndings(" ") + "\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public IReadOnlyList<NativeAccessEvent> Read()
    {
        lock (_gate)
        {
            if (!File.Exists(Path)) return [];
            var list = new List<NativeAccessEvent>();
            foreach (var line in File.ReadLines(Path))
            {
                try { if (JsonSerializer.Deserialize<NativeAccessEvent>(line, Json.Options) is { } entry) list.Add(entry); }
                catch (JsonException) { }
            }
            return list;
        }
    }
}
