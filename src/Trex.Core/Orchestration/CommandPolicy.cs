namespace Trex.Core.Orchestration;

/// <summary>
/// The one shell-command policy for every agent that takes command rules (Claude Code, Antigravity).
/// Without Full Access an agent may run only the read-only commands below and the exact commands the user approved for this request;
/// any other command is denied by the agent and T-Rex asks the user. Full Access is the only way to allow any command.
/// </summary>
public static class CommandPolicy
{
    /// <summary>A command the policy allows. <see cref="AnyArguments"/> allows it with any arguments; otherwise the whole line must match.</summary>
    public sealed record Rule(string Command, bool AnyArguments);

    /// <summary>
    /// Read-only probes agents use most. Commands that can write through an option (git diff --output, git log --output, find -delete) are exact only.
    /// </summary>
    public static IReadOnlyList<Rule> ReadOnly { get; } =
    [
        new("git status", true), new("git diff", false), new("git log", false), new("git branch", false), new("git rev-parse HEAD", false),
        new("pwd", false), new("ls", true), new("dir", true),
        new("where", true), new("which", true),
        new("python --version", false), new("python -V", false), new("python3 --version", false), new("node --version", false),
        new("ffmpeg -version", false), new("ffmpeg -hide_banner -version", false), new("ffprobe -version", false), new("blender --version", false),
    ];

    /// <summary>The longest command the approval dialog shows in full. A longer denied command is refused, never approved in part.</summary>
    public const int MaxApprovableLength = 2000;

    /// <summary>The rules of one invocation: the read-only list plus the exact commands the user approved. Null means any command (Full Access).</summary>
    public static IReadOnlyList<Rule>? RulesFor(bool allowAnyCommand, IEnumerable<string> approvedCommands) =>
        allowAnyCommand ? null : [.. ReadOnly, .. approvedCommands.Where(IsApprovable).Distinct(StringComparer.Ordinal).Select(command => new Rule(command, false))];

    /// <summary>A command the user can be asked about: one line, shown in full.</summary>
    public static bool IsApprovable(string command) =>
        command.Length is > 0 and <= MaxApprovableLength && !command.Contains('\n') && !command.Contains('\r') && command.Trim() == command;

    /// <summary>Claude Code --allowedTools entries. "Bash(cmd)" matches exactly; "Bash(cmd:*)" matches the command with any arguments.</summary>
    public static IReadOnlyList<string> ClaudeRules(IReadOnlyList<Rule>? rules) =>
        rules is null ? ["Bash"] : [.. rules.Select(rule => rule.AnyArguments ? $"Bash({rule.Command}:*)" : $"Bash({rule.Command})")];

    /// <summary>
    /// Antigravity allow rules. agy matches the whole command line exactly (only a lone "*" is a wildcard), so a rule with any arguments
    /// becomes its bare command only.
    /// </summary>
    public static IReadOnlyList<string> AntigravityRules(IReadOnlyList<Rule>? rules) =>
        rules is null ? ["command(*)"] : [.. rules.Select(rule => $"command({rule.Command})")];

    /// <summary>Whether a command line is allowed by the rules, with the same matching the agents use.</summary>
    public static bool Allows(IReadOnlyList<Rule>? rules, string command)
    {
        if (rules is null) return true;
        var line = command.Trim();
        return rules.Any(rule => line == rule.Command || rule.AnyArguments && line.StartsWith(rule.Command + " ", StringComparison.Ordinal)
            && line.IndexOfAny(['&', '|', ';', '>', '<', '`', '$', '\n']) < 0);
    }
}
