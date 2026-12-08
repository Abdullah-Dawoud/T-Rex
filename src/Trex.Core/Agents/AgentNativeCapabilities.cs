namespace Trex.Core.Agents;

public sealed record NativeCapability(string Name, bool? Supported, string Does, string Brief, string Evidence);
public sealed record NativeCapabilityProfile(IReadOnlyList<NativeCapability> Items)
{
    /// <summary>
    /// What this agent can do, in the words a person uses. The first line is the whole answer for someone who reads no further,
    /// built from the capabilities the agent actually has; the one limit, that T-Rex cannot watch it work, is the first line of
    /// the detail rather than the headline, because the disclaimer is not what a person came to read. Each capability line then
    /// leads with the fact of what happens, and a capability the agent does not have is a plain no.
    /// </summary>
    public string Summary => string.Join("\n", Lines());
    private IEnumerable<string> Lines()
    {
        yield return Headline();
        yield return "T-Rex cannot watch it work; it reads the agent's own reports.";
        foreach (var item in Items)
        {
            var fact = item.Supported is true ? item.Does.Length > 0 ? item.Does : "yes"
                : item.Supported is false ? "no" : "not sure";
            yield return $"{item.Name}: {fact}." + (item.Evidence.Length > 0 ? " " + item.Evidence : "");
        }
    }

    /// <summary>
    /// One short line from the abilities a person actually cares about, so the visible line cannot claim something the detail
    /// below denies and cannot grow into the list it is supposed to summarise. Everything not named here is in the body.
    /// </summary>
    private string Headline()
    {
        var brief = Items.Where(item => item.Supported is true && item.Brief.Length > 0).Select(item => item.Brief).ToList();
        if (brief.Count == 0) return "This agent cannot read files, edit files, run commands, open pages or accept images.";
        var body = brief.Count == 1 ? brief[0] : string.Join(", ", brief.Take(brief.Count - 1)) + " and " + brief[^1];
        return "This agent " + body + ".";
    }
}

/// <summary>Adapter-path evidence, not a claim about every model or undocumented provider feature.</summary>
public static class AgentNativeCapabilities
{
    internal static string PermissionRequest(IAgentAdapter adapter, AgentInvocation invocation) => adapter switch
    {
        CodexAdapter => (invocation.RecoveryReadOnly ? "Read-only sandbox, shell tool off (recovery inspection)."
            : invocation.WritesSwitchedOff ? "Read-only sandbox (project writes switched off)."
            : invocation.NativeAccess switch
            {
                NativeAccessLevel.Full => "danger-full-access sandbox (Codex's sandbox off).",
                NativeAccessLevel.Extended => "Workspace-write sandbox with network.",
                _ => "Workspace-write sandbox. Shell network " + (invocation.AllowNetwork ? "requested" : "subject to provider settings") + ".",
            }) + (invocation.CommandsSwitchedOff && !invocation.RecoveryReadOnly ? " Shell tool off (Run commands switched off)." : ""),
        ClaudeCodeAdapter => invocation.NativeAccess == NativeAccessLevel.Full && !invocation.WritesSwitchedOff && !invocation.CommandsSwitchedOff ? "bypassPermissions permission mode."
            : (invocation.WritesSwitchedOff ? "default permission mode: edits are refused (project writes switched off). " : "acceptEdits permission mode. ")
              + (invocation.CommandsSwitchedOff ? "No command pre-approved (Run commands switched off)."
                  : !invocation.WritesSwitchedOff && (invocation.NativeAccess != NativeAccessLevel.Standard || invocation.AllowAnyCommand) ? "Any Bash command pre-approved."
                  : "Listed and approved Bash commands pre-approved."),
        OpenCodeAdapter => (!invocation.AllowWrites ? "OpenCode plan agent requested."
            : invocation.AllowCommands && !invocation.CommandsSwitchedOff ? "OpenCode auto approval requested. Explicit provider denials apply."
            : "OpenCode native approval policy applies.") + OpenCodeSwitch(invocation),
        GeminiCliAdapter => invocation.WritesSwitchedOff ? "Gemini default approval mode requested: edits and commands are refused (project writes switched off)."
            : invocation.NativeAccess == NativeAccessLevel.Full && !invocation.CommandsSwitchedOff ? "Gemini yolo approval mode requested."
            : "Gemini auto_edit requested. Other tools follow native policy.",
        AntigravityAdapter => AntigravityAdapter.UsesWorkspaceMode(invocation)
            ? "Antigravity auto mode requested, no forced terminal sandbox. Provider approval rules apply."
            : "Antigravity default mode with session allow rules for "
              + (invocation.CommandsSwitchedOff ? (invocation.WritesSwitchedOff ? "nothing" : "file tools only") + " (Run commands switched off)."
                  : invocation.WritesSwitchedOff ? "listed commands only (project writes switched off)." : "file tools and listed commands."),
        _ => "",
    };

    /// <summary>
    /// What a switch the user turned off does on OpenCode: its own permission rules, merged after the user's and the project's config, so the
    /// shell or the file tools are refused and no opencode.json can re-allow them.
    /// </summary>
    private static string OpenCodeSwitch(AgentInvocation invocation)
    {
        var text = "";
        if (invocation.CommandsSwitchedOff || !invocation.AllowCommands)
            text += (invocation.CommandsSwitchedOff ? " Run commands is off" : " This call may not run commands")
                + ": OpenCode is given its own permission rules that refuse every shell command"
                + (invocation.ApprovedCommands.Any(Orchestration.CommandPolicy.IsApprovable) ? ", except the commands you approved for this request" : "") + ".";
        if (invocation.WritesSwitchedOff) text += " Project writes are off: OpenCode is given its own permission rules that refuse every file edit.";
        return text;
    }

    public static NativeCapabilityProfile For(IAgentAdapter adapter)
    {
        var streaming = adapter.Id is "codex" or "claude-code" or "opencode" or "ollama" or "antigravity";
        return new(new NativeCapability[]
        {
            new("File inspection", adapter.Capabilities.Contains(Capability.ReadFiles), "reads your project files", "reads files", "Your project permissions still apply."),
            new("File editing", adapter.CanWriteFiles, "changes files under its own write controls", "edits files", ""),
            new("Terminal", adapter.Capabilities.Contains(Capability.RunCommands), "runs commands under its own permission controls", "runs commands", ""),
            new("Browser", adapter.Capabilities.Contains(Capability.Browser), "opens pages with a tool you approved", "opens pages", ""),
            new("Image input", adapter.ModelSettings.SupportsVision, "accepts images", "accepts images", "Accepting an image does not mean it can make or edit one."),
            new("MCP", adapter.Capabilities.Contains(Capability.Mcp), "uses its own servers when allowed, T-Rex's otherwise", "", ""),
            new("Planning", adapter.Capabilities.Contains(Capability.Planning), "plans the steps before it acts", "", ""),
            new("Model selection", adapter.ModelSettings.SupportsModelSelection, "takes a model you choose", "", ""),
            new("Streaming activity", streaming, "shows the progress it makes public", "", ""),
            new("Sub-agents", null, "", "", "Only when the agent reports them."),
            new("Usage", null, "", "", "Only what the provider reports. Nothing is estimated."),
            new("Session resume", null, "", "", "Not checked on this path. T-Rex passes a short handover instead."),
            new("Context usage", null, "", "", "Only when the provider reports it."),
        });
    }
}
