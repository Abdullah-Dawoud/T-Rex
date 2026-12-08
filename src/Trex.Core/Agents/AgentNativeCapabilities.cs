namespace Trex.Core.Agents;

public sealed record NativeCapability(string Name, bool? Supported, bool TelemetryExposed, string Evidence);
public sealed record NativeCapabilityProfile(IReadOnlyList<NativeCapability> Items)
{
    public string Summary => string.Join("\n", Items.Select(item => $"{item.Name}: {(item.Supported is true ? "Supported" : item.Supported is false ? "Not supported by adapter" : "Not verified")}; {(item.TelemetryExposed ? "events available" : "details not exposed")}. {item.Evidence}"));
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
        var nativeMcp = adapter.Id is "codex" or "claude-code";
        return new(new NativeCapability[]
        {
            new("File inspection", adapter.Capabilities.Contains(Capability.ReadFiles), false, "Declared adapter capabilities; project permissions still apply."),
            new("File editing", adapter.CanWriteFiles, adapter.Id == "codex", "Native adapter write controls retained."),
            new("Terminal", adapter.Capabilities.Contains(Capability.RunCommands), adapter.Id == "codex", "Native tools retain existing permission controls."),
            new("Browser", adapter.Capabilities.Contains(Capability.Browser), false, "Available only with the approved native or connected tool."),
            new("Image input", adapter.ModelSettings.SupportsVision, false, "Adapter model settings; image input does not imply image generation or editing."),
            new("MCP", adapter.Capabilities.Contains(Capability.Mcp), nativeMcp, "Native path when permitted; enforced gateway for constrained calls."),
            new("Planning", adapter.Capabilities.Contains(Capability.Planning), false, "Declared adapter capabilities."),
            new("Model selection", adapter.ModelSettings.SupportsModelSelection, false, "Adapter model settings."),
            new("Streaming activity", streaming, streaming, "Only public operational events are parsed."),
            new("Sub-agents", null, adapter.Id is "codex" or "claude-code", "Sub-agent details not exposed by provider unless explicit native events arrive."),
            new("Usage", null, true, "Nullable provider-reported fields; no estimates."),
            new("Session resume", null, false, "Not verified for this execution path. T-Rex supplies a compact handoff."),
            new("Context usage", null, false, "Not reported by provider unless explicitly supplied."),
        });
    }
}
