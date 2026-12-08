using System.Diagnostics;
using System.Text.Json;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Skills;

namespace Trex.Core.Connections;

/// <summary>A bounded, non-AI check. Tool names alone never authorize a diagnostic operation.</summary>
public sealed class McpDiagnostics(IPlatformService platform, SkillManager skills, McpProbe probe, ConnectionCheckStore store, Func<bool>? profileAllows = null)
{
    public async Task<ConnectionCheck> RunAsync(string skillId, bool authorizeRead, CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        var watch = Stopwatch.StartNew();
        var configuration = ""; var scope = ConnectionCheckNames.DiagnosticScope;
        ConnectionCheck Finish(bool connected, string message, string next, bool verified = false, string tool = "")
        {
            var check = new ConnectionCheck { SkillId = skillId, Agent = ConnectionCheckNames.LocalDiagnostic, Ok = connected,
                Message = message, NextAction = next, ToolVerified = verified, Tool = tool, Scope = scope,
                Configuration = configuration, DurationMs = watch.Elapsed.TotalMilliseconds };
            store.RecordDiagnostic(check); return check;
        }
        InstalledSkill? Current() => skills.Installed().FirstOrDefault(item => item.Id == skillId);
        bool Allowed(InstalledSkill skill) => (profileAllows?.Invoke() ?? true) && !skills.SafeMode && skill.Enabled && skill.DisabledReason.Length == 0
            && skill.Manifest.Kind == SkillKind.Mcp && skills.IntegrityProblem(skill) is null
            && skill.Manifest.Permissions.All(Enum.IsDefined)
            && skill.PermissionChoices.All(pair => Enum.IsDefined(pair.Key) && Enum.IsDefined(pair.Value) && pair.Value != PermissionChoice.Deny);
        var installed = Current();
        if (installed is null) return Finish(false, "This capability is not installed.", "Review and install this capability.");
        var spec = skills.SpecFor(installed);
        configuration = ConnectionTester.Configuration(installed, spec);
        if (!Allowed(installed)) return Finish(false, "Access is blocked, disabled or package validation failed.", "Review enablement and permissions; repair package integrity if needed.");
        if (spec is null) return Finish(false, "Configuration is incomplete; a setting or credential is missing.", "Complete connection setup.");
        if (spec.IsRemote)
            return Finish(false, "Remote diagnostics require a separately reviewed service check. No account was contacted.", "Use connection setup to review the endpoint and account access.");
        if (platform.FindExecutable(spec.Command) is null && !platform.IsExecutable(spec.Command))
            return Finish(false, "Executable or runtime was not found: " + Path.GetFileName(spec.Command), "Repair the command path or install the declared runtime, then retry.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout ?? TimeSpan.FromSeconds(20));
        try
        {
            limit.Token.ThrowIfCancellationRequested();
            await using var session = await probe.OpenSessionAsync(spec, limit.Token).ConfigureAwait(false);
            if (session.Tools.Count == 0 && session.Resources.Count == 0 && session.ResourceTemplates.Count == 0)
                return Finish(false, "Server initialized but exposes no tools or listed resources.", "Review the server capabilities and configuration, then retry.");
            foreach (var tool in session.Tools)
            {
                using var schema = JsonDocument.Parse(tool.InputSchema);
                if (string.IsNullOrWhiteSpace(tool.Name) || schema.RootElement.ValueKind != JsonValueKind.Object
                    || !schema.RootElement.TryGetProperty("type", out var type) || type.GetString() != "object"
                    || schema.RootElement.TryGetProperty("required", out var required) && (required.ValueKind != JsonValueKind.Array || required.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String)))
                    return Finish(false, "A listed tool has an invalid input schema.", "Update or repair the server; its tool schema must describe an object.");
            }
            if (session.Tools.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != session.Tools.Count)
                return Finish(false, "The server lists duplicate tool names.", "Update or repair the server before using its tools.");
            bool StillAuthorized() => Current() is { } current && Allowed(current)
                && ConnectionTester.Configuration(current, skills.SpecFor(current)) == configuration;
            if (!StillAuthorized()) return Finish(false, "Configuration or permissions changed during this check.", "Review the current configuration and retry.");
            if (!authorizeRead) return Finish(true, $"Connected; {session.Tools.Count} tool schemas checked. No tool or resource was called.", "Authorize a harmless read to verify an operation, or test through an agent separately.");
            // Only reviewed, fixed argument calls are allowed. Generic read/get/list names are insufficient.
            var reviewed = installed.Manifest.Trust is SkillTrust.Curated or SkillTrust.Verified
                && skills.Catalog().Skills.FirstOrDefault(item => item.Id == skillId) is { } catalog
                && JsonSerializer.Serialize(catalog.Mcp) == JsonSerializer.Serialize(installed.Manifest.Mcp);
            (string Tool, string Arguments)? pick = reviewed ? skillId switch
            {
                "playwright-mcp" => ("browser_tabs", "{\"action\":\"list\"}"),
                "chrome-devtools-mcp" => ("list_pages", "{}"),
                Trex.Core.Teams.AutodeskBridge.SkillId => ("autodesk_list_instances", "{}"),
                _ => null,
            } : null;
            string operation;
            if (pick is { } call && session.Tools.Any(item => item.Name == call.Tool))
            {
                using var args = JsonDocument.Parse(call.Arguments);
                await session.CallAsync(call.Tool, args.RootElement, limit.Token).ConfigureAwait(false);
                operation = call.Tool;
            }
            else if (session.Resources.FirstOrDefault() is { } resource)
            {
                await session.ReadResourceAsync(resource.Uri, limit.Token).ConfigureAwait(false);
                operation = "resources/read";
            }
            else return Finish(true, "Connected; schemas checked. No reviewed harmless diagnostic operation is available.", "Use an explicitly reviewed task to test the required operation; agent access remains unverified.");
            if (!StillAuthorized()) return Finish(false, "Configuration or permissions changed before the check completed.", "Review the current configuration and retry.");
            return Finish(true, "Harmless read completed. This proves only the named operation; agent access remains unverified.", "Attach to a compatible agent; an agent test is separate and may consume provider quota.", true, operation);
        }
        catch (OperationCanceledException)
        {
            return Finish(false, cancellationToken.IsCancellationRequested ? "Check cancelled. No successful evidence was recorded." : "Server initialization, listing or read timed out.",
                cancellationToken.IsCancellationRequested ? "Retry when ready." : "Check runtime, command arguments and server output, then retry.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or JsonException or KeyNotFoundException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return Finish(false, "Connection check failed: " + Redactor.Redact(ex.Message), "Review command arguments, runtime and server configuration, then retry.");
        }
    }
}
