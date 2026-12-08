using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Skills;

namespace Trex.Core.Connections;

/// <summary>
/// The result of testing a connection the way a request uses it: the agent gets
/// the real connection, sees its tools and calls one harmless read-only tool.
/// A connection is shown as Connected only after such a test succeeded.
/// </summary>
public sealed record ConnectionCheck
{
    public required string SkillId { get; init; }
    /// <summary>Agent id the test ran with.</summary>
    public required string Agent { get; init; }
    public bool Ok { get; init; }
    /// <summary>The agent reported using a tool of this server.</summary>
    public bool ToolSeen { get; init; }
    /// <summary>The server answered; only the selected agent process failed.</summary>
    public bool AgentFailure { get; init; }
    /// <summary>Bridge host works, but its application or current document is missing.</summary>
    public bool EnvironmentMissing { get; init; }
    /// <summary>The read-only tool that was called, when one was.</summary>
    public string Tool { get; init; } = "";
    public string Message { get; init; } = "";
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
    /// <summary>What was tested (package version and command); a changed connection needs a new test.</summary>
    public string Configuration { get; init; } = "";
    public double DurationMs { get; init; }
    public string Scope { get; init; } = "";
    public bool ToolVerified { get; init; }
    public string NextAction { get; init; } = "";
}

/// <summary>Turns the name a check records into the name a person should read. Records are never rewritten.</summary>
public static class ConnectionCheckNames
{
    /// <summary>The name stored on a connection check that did not involve an AI.</summary>
    public const string Recorded = "T-Rex MCP handshake";
    /// <summary>The name stored on the local, non-AI diagnostic.</summary>
    public const string LocalDiagnostic = "T-Rex local diagnostic";
    public static string Agent(string agent) => agent switch
    {
        Recorded => "Connection check",
        LocalDiagnostic => "T-Rex without an AI",
        _ => agent,
    };

    /// <summary>The scope a local diagnostic records. Stored checks keep it; screens read it through <see cref="Scope"/>.</summary>
    public const string DiagnosticScope = "Local process · real MCP protocol; no AI";

    /// <summary>The recorded scope as a sentence a person reads. Text this does not know is shown as it was recorded.</summary>
    public static string Scope(string scope) => scope == DiagnosticScope ? "It ran on this computer without an AI" : scope;
}

/// <summary>Chooses the latest applicable observation without confusing server health with agent use.</summary>
public sealed record ConnectionEvidence(ConnectionCheck? Agent, ConnectionCheck? Diagnostic, ConnectionCheck? Handshake)
{
    public static ConnectionEvidence From(IReadOnlyDictionary<string, ConnectionCheck> checks, string id, string configuration, DateTimeOffset now)
    {
        ConnectionCheck? Current(string key, TimeSpan age) => checks.GetValueOrDefault(key) is { } value
            && configuration.Length > 0 && value.Configuration == configuration
            && value.At <= now && now - value.At <= age ? value : null;
        return new(Current(id, TimeSpan.FromHours(24)), Current("diagnostic|" + id, TimeSpan.FromMinutes(15)),
            Current("handshake|" + id, TimeSpan.FromMinutes(15)));
    }

    public ConnectionCheck? Latest => new[] { Agent, Diagnostic, Handshake }.OfType<ConnectionCheck>()
        .OrderByDescending(check => check.At).ThenBy(check => check.Ok).FirstOrDefault();

    public bool AgentVerified => Latest?.Ok == true && Agent is { Ok: true, ToolSeen: true }
        && !new[] { Diagnostic, Handshake }.OfType<ConnectionCheck>().Any(check => !check.Ok && check.At >= Agent.At);
}

/// <summary>T-Rex provides connected tools to enabled agents through native MCP or its tool gateway.</summary>
public static class AgentToolSupport
{
    public static bool CanReceive(IAgentAdapter adapter, SkillManifest manifest) => SkillManager.ProviderCompatible(manifest, adapter);

    /// <summary>The enabled agents that can use the connection, and the ones that cannot.</summary>
    public static (IReadOnlyList<IAgentAdapter> Usable, IReadOnlyList<IAgentAdapter> NotUsable) Split(AgentRegistry registry, IEnumerable<string> enabledAgents, SkillManifest manifest)
    {
        var enabled = enabledAgents.Select(registry.Get).OfType<IAgentAdapter>().ToList();
        return (enabled.Where(adapter => CanReceive(adapter, manifest)).ToList(), enabled.Where(adapter => !CanReceive(adapter, manifest)).ToList());
    }
}

/// <summary>Stores the last connection test per connection (it survives restarts; disconnecting forgets it).</summary>
public sealed class ConnectionCheckStore(IPlatformService platform)
{
    private readonly object _lock = new();
    private string FilePath => Path.Combine(platform.Paths.DataRoot, "connection-checks.json");

    private Dictionary<string, ConnectionCheck> Load()
    {
        try { return Json.ReadFile<Dictionary<string, ConnectionCheck>>(FilePath) ?? new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    public ConnectionCheck? Get(string skillId) { lock (_lock) return Load().GetValueOrDefault(skillId); }
    /// <summary>A single immutable-by-convention disk snapshot for catalog projections.</summary>
    public IReadOnlyDictionary<string, ConnectionCheck> Snapshot() { lock (_lock) return Load(); }
    public ConnectionCheck? GetHandshake(string skillId) { lock (_lock) return Load().GetValueOrDefault("handshake|" + skillId); }
    public ConnectionCheck? GetDiagnostic(string skillId) { lock (_lock) return Load().GetValueOrDefault("diagnostic|" + skillId); }
    public void RecordDiagnostic(ConnectionCheck check)
    {
        lock (_lock)
        {
            var all = Load(); all["diagnostic|" + check.SkillId] = check; Json.WriteFile(FilePath, all);
        }
    }
    public ConnectionCheck? BlockingHandshake(string skillId, string configuration, ConnectionCheck? agentCheck)
    {
        var handshake = GetHandshake(skillId);
        return handshake is { Ok: false } && handshake.Configuration == configuration && (agentCheck is null || handshake.At >= agentCheck.At) ? handshake : null;
    }
    public void RecordHandshake(ConnectionCheck check)
    {
        lock (_lock)
        {
            var all = Load();
            all["handshake|" + check.SkillId] = check with { Agent = "T-Rex MCP handshake", ToolSeen = false, Tool = "" };
            Json.WriteFile(FilePath, all);
        }
    }

    public void Record(ConnectionCheck check)
    {
        lock (_lock)
        {
            var all = Load();
            all[check.SkillId] = check;
            Json.WriteFile(FilePath, all);
        }
    }

    public void Forget(string skillId)
    {
        lock (_lock)
        {
            var all = Load();
            var changed = all.Remove(skillId);
            changed |= all.Remove("handshake|" + skillId);
            changed |= all.Remove("diagnostic|" + skillId);
            if (changed) Json.WriteFile(FilePath, all);
        }
    }
}

/// <summary>Picks a tool that only reads, from the tools a server lists.</summary>
public static class ReadOnlyTools
{
    /// <summary>Known harmless calls for reviewed servers (tool name, arguments).</summary>
    private static readonly Dictionary<string, (string Tool, string Arguments)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["playwright-mcp"] = ("browser_tabs", """{"action":"list"}"""),
        ["chrome-devtools-mcp"] = ("list_pages", "{}"),
        ["context7"] = ("resolve-library-id", """{"libraryName":"react"}"""),
        ["web-fetch"] = ("fetch", """{"url":"https://example.com"}"""),
        [Trex.Core.Teams.AutodeskBridge.SkillId] = ("autodesk_list_instances", "{}"),
    };

    /// <summary>True only for a call on T-Rex's reviewed list for this connection. A name that merely looks like a read is not reviewed.</summary>
    public static bool IsReviewed(string skillId, string tool) => Known.TryGetValue(skillId, out var known) && known.Tool == tool;

    private static readonly Regex Reading = new(@"(^|[_\-.])(list|get|read|status|version|info|describe)([_\-.]|$)", RegexOptions.IgnoreCase);
    private static readonly Regex Changing = new(@"(create|update|delete|remove|write|send|post|submit|click|type|fill|press|drag|upload|move|rename|set|add|insert|execute|run|install|deploy|merge|push|close|kill|navigate)", RegexOptions.IgnoreCase);

    /// <returns>The tool to call and its arguments, or null when the server lists no tool that clearly only reads.</returns>
    public static (string Tool, string Arguments)? Pick(string skillId, IReadOnlyList<string> tools, IReadOnlyList<McpToolDescription>? descriptions = null)
    {
        if (Known.TryGetValue(skillId, out var known) && tools.Contains(known.Tool)) return known;
        bool NoRequiredArguments(string name)
        {
            var description = descriptions?.FirstOrDefault(d => d.Name == name);
            if (description is null) return descriptions is null;
            try
            {
                using var schema = JsonDocument.Parse(description.InputSchema);
                return !schema.RootElement.TryGetProperty("required", out var required) || required.ValueKind == JsonValueKind.Array && required.GetArrayLength() == 0;
            }
            catch (JsonException) { return false; }
        }
        var reading = tools.FirstOrDefault(tool => Reading.IsMatch(tool) && !Changing.IsMatch(tool) && NoRequiredArguments(tool));
        return reading is null ? null : (reading, "");
    }
}

/// <summary>
/// "Test with agent": starts the chosen agent with only this connection, in an
/// empty folder with no file changes and no commands, and asks it to call one
/// read-only tool. Passes only when the agent reported using the server's tool
/// and the call returned without an error.
/// </summary>
public sealed class ConnectionTester(IPlatformService platform, SkillManager skills, AgentRegistry registry, McpProbe probe, ConnectionCheckStore store, TrexLog? log = null)
{
    public const string OkMarker = "TREX_TEST_OK";
    public const string FailedMarker = "TREX_TEST_FAILED";

    /// <summary>A short fingerprint of what the connection runs; a different one means the last test no longer applies.</summary>
    public static string Configuration(InstalledSkill skill, McpServerSpec? spec)
    {
        // Hash the complete invocation identity. Argument boundaries, environment,
        // and bearer selection matter; persisted evidence must contain no secret values.
        var identity = JsonSerializer.Serialize(new
        {
            skill.Manifest.Version, spec?.Name, spec?.Command, spec?.Arguments, spec?.Url,
            skill.Enabled, skill.DisabledReason, skill.Manifest.Permissions,
            PermissionChoices = skill.PermissionChoices.OrderBy(pair => pair.Key).ToArray(),
            spec?.BearerEnvironmentVariable,
            Environment = spec?.SecretEnvironment.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
        });
        // Named headers join the identity only when present, so evidence for servers without them stays valid.
        if (spec?.SecretHeaders is { Count: > 0 } headers)
            identity += JsonSerializer.Serialize(headers.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).ToArray());
        return "mcp-v2|" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)));
    }

    /// <param name="confirmCall">
    /// Asks the user about the exact test call when T-Rex cannot verify the chosen tool only reads (its name comes from the server).
    /// Null means such a call is not made.
    /// </param>
    public async Task<ConnectionCheck> TestAsync(string skillId, string agentId, CancellationToken cancellationToken, TimeSpan? timeout = null,
        Func<McpCallApproval, CancellationToken, Task<bool>>? confirmCall = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        ConnectionCheck Result(bool ok, string message, bool seen = false, string tool = "", string configuration = "", bool agentFailure = false, bool environmentMissing = false) =>
            new() { SkillId = skillId, Agent = agentId, Ok = ok, ToolSeen = seen, ToolVerified = ok && seen, Tool = tool, Message = message, Configuration = configuration, AgentFailure = agentFailure, EnvironmentMissing = environmentMissing,
                DurationMs = watch.Elapsed.TotalMilliseconds, Scope = "Real MCP operation through selected adapter; adapter may be a local fixture" };

        var installed = skills.Installed().FirstOrDefault(skill => skill.Id == skillId);
        if (installed is null) return Result(false, "Not installed.");
        if (skills.SafeMode || !installed.Enabled || installed.DisabledReason.Length > 0 || skills.IntegrityProblem(installed) is not null)
            return Result(false, "Capability is disabled, blocked by safe mode or needs package repair.");
        if (installed.Manifest.Permissions.Any(permission => !Enum.IsDefined(permission))
            || installed.PermissionChoices.Any(choice => !Enum.IsDefined(choice.Key) || !Enum.IsDefined(choice.Value) || choice.Value == PermissionChoice.Deny))
            return Result(false, "Permission is denied or invalid. Review permissions before testing.");
        var adapter = registry.Get(agentId);
        if (adapter is null) return Result(false, "This agent is not available.");
        if (!AgentToolSupport.CanReceive(adapter, installed.Manifest)) return Result(false, "This agent does not support this capability.");
        var spec = skills.SpecFor(installed);
        if (spec is null) return Result(false, "The connection is not configured: a key or setting is missing.");
        var configuration = Configuration(installed, spec);
        bool StillAuthorized() => skills.Installed().FirstOrDefault(item => item.Id == skillId) is { } current
            && current.Enabled && !skills.SafeMode && current.DisabledReason.Length == 0
            && current.PermissionChoices.All(pair => Enum.IsDefined(pair.Key) && Enum.IsDefined(pair.Value) && pair.Value != PermissionChoice.Deny)
            && Configuration(current, skills.SpecFor(current)) == configuration;

        // 1. The server itself answers (handshake and tool list).
        var bridge = skillId == Trex.Core.Teams.AutodeskBridge.SkillId;
        var server = await probe.TestAsync(spec, cancellationToken, TimeSpan.FromSeconds(90), bridge ? "autodesk_list_instances" : null).ConfigureAwait(false);
        if (!server.Ok) return Record(Result(false, "Server check failed: " + server.Message, configuration: configuration));
        if (bridge)
        {
            if (!server.Tools.Contains("autodesk_list_instances"))
                return Record(Result(false, "Bridge host is installed but its discovery tool is missing. Reinstall the T-Rex integration.", configuration: configuration, environmentMissing: true));
            if (AutodeskBridgeInstaller.ConnectedProducts(server.ToolOutput).Count == 0)
                return Record(Result(false, "Bridge host works, but no Revit or AutoCAD instance is connected. Open the application and load the T-Rex integration, then test again.", configuration: configuration, environmentMissing: true));
            if (AutodeskBridgeInstaller.DocumentProducts(server.ToolOutput).Count == 0)
                return Record(Result(false, "Application connected, but no document is open. Open a document, then test again.", configuration: configuration, environmentMissing: true));
        }
        // 2. A resource-only server is useful too: prove T-Rex can read one listed document.
        var pick = ReadOnlyTools.Pick(skillId, server.Tools, server.Descriptions);
        // Only a reviewed call (T-Rex's list for this connection) or a protocol resource read runs without asking.
        var reviewed = pick is { } chosenPick && ReadOnlyTools.IsReviewed(skillId, chosenPick.Tool);
        var advertised = server.Tools;
        if (server.Tools.Count == 0)
        {
            try
            {
                await using var resourceSession = await probe.OpenSessionAsync(spec, cancellationToken).ConfigureAwait(false);
                if (!StillAuthorized()) return Record(Result(false, "Configuration or permission changed before reading the resource. Review setup and retry.", configuration: configuration));
                if (resourceSession.Resources.FirstOrDefault() is not { } resource)
                    return Record(Result(false, "The server started but offers no tools or listed resources.", configuration: configuration));
                await resourceSession.ReadResourceAsync(resource.Uri, cancellationToken).ConfigureAwait(false);
                pick = (McpCallPolicy.ReadResource, JsonSerializer.Serialize(new { uri = resource.Uri }));
                reviewed = true;
                advertised = [pick.Value.Tool];
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException)
            {
                return Record(Result(false, "The server's resource could not be read: " + Redactor.Redact(ex.Message), configuration: configuration));
            }
        }

        if (pick is null)
            return Record(Result(false, "The tool responds, but no approved automatic test call is available. Use an explicitly reviewed task to test it with an AI.", configuration: configuration, environmentMissing: true));
        if (!reviewed && confirmCall is null)
            return Record(Result(false, $"The tool responds. T-Rex cannot verify that \"{pick.Value.Tool}\" only reads, so it did not call it. Test from the app to approve the exact call, or use an explicitly reviewed task.", configuration: configuration, environmentMissing: true));
        if (!StillAuthorized()) return Record(Result(false, "Configuration or permission changed during the server check. Review setup and retry.", configuration: configuration));

        // 3. The agent receives only the fixed harmless call selected above.
        var folder = Path.Combine(platform.Paths.Temp, "connection-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var used = new List<string>();
        try
        {
            var detection = registry.DetectionForRun(agentId);
            var invocation = new AgentInvocation
            {
                Prompt = Prompt(spec.Name, pick, advertised),
                WorkingDirectory = folder,
                AllowWrites = false,
                AllowCommands = false,
                AllowNetwork = true,
                Timeout = timeout ?? TimeSpan.FromMinutes(4),
                McpServers = [spec],
                ForceGateway = true,
                ValidateMcpCall = (_, _) => StillAuthorized(),
                TrustedReadOnlyMcpTool = reviewed ? (candidate, tool) => ReferenceEquals(candidate, spec) && tool == pick.Value.Tool : null,
                ApproveSensitiveTool = reviewed || confirmCall is null ? null
                    : (call, token) => call.Server == spec.Name && call.Tool == pick.Value.Tool ? confirmCall(call, token) : Task.FromResult(false),
                AllowedMcpTools = new HashSet<string>(pick is { } safe ? [spec.Name + "/" + safe.Tool] : [], StringComparer.Ordinal),
                FixedMcpArguments = pick is { } fixedCall ? new Dictionary<string, string> { [spec.Name + "/" + fixedCall.Tool] = string.IsNullOrWhiteSpace(fixedCall.Arguments) ? "{}" : fixedCall.Arguments } : null,
                Label = "connection test " + skillId,
                OnActivity = activity => { if (activity.Kind == ActivityKind.ToolFinished && activity.Source == Trex.Core.Sessions.RuntimeEventSource.Trex
                    && activity.EventKind == Trex.Core.Sessions.RuntimeEventKind.ToolCompleted) lock (used) used.Add(activity.Text); },
            };
            var run = await new AgentCapabilityGateway(probe).RunAsync(adapter, detection, invocation, cancellationToken).ConfigureAwait(false);
            List<string> events;
            lock (used) events = used.ToList();
            var seen = events.Any(text => text.Contains(spec.Name, StringComparison.OrdinalIgnoreCase) || advertised.Any(tool => text.Contains(tool, StringComparison.OrdinalIgnoreCase)));
            var reply = run.Text ?? "";
            if (!StillAuthorized()) return Record(Result(false, "Configuration or permission changed before the agent check completed. Review setup and retry.", configuration: configuration));
            if (!run.Success)
            {
                var agentFailure = run.Outcome is RunOutcome.StartFailed or RunOutcome.AuthRequired or RunOutcome.NoResult or RunOutcome.TimedOut or RunOutcome.Unavailable
                    || run.Outcome == RunOutcome.Failed && run.ExitCode is not null;
                return Record(Result(false, $"{adapter.Name} could not run the test: {run.Reason}", seen, pick?.Tool ?? "", configuration, agentFailure));
            }
            if (!seen) return Record(Result(false, $"{adapter.Name} did not receive the tools of this connection.", false, pick?.Tool ?? "", configuration));
            if (reply.Contains(FailedMarker, StringComparison.Ordinal) || !reply.Contains(OkMarker, StringComparison.Ordinal))
                return Record(Result(false, $"{adapter.Name} saw the tools, but the read-only call failed: {Reason(reply)}", true, pick?.Tool ?? "", configuration));
            var message = pick is null
                ? $"{adapter.Name} sees {server.Tools.Count} tools. This connection has no tool that only reads, so none was called."
                : $"{adapter.Name} called {pick.Value.Tool} successfully.";
            return Record(Result(true, message, true, pick?.Tool ?? "", configuration));
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private ConnectionCheck Record(ConnectionCheck check)
    {
        // A failed agent process does not revoke an earlier successful server/tool check.
        if (!(check.AgentFailure && store.Get(check.SkillId) is { Ok: true } previous && previous.Configuration == check.Configuration))
            store.Record(check);
        log?.Write("connection_test", new { skill = check.SkillId, agent = check.Agent, ok = check.Ok, seen = check.ToolSeen, tool = check.Tool });
        return check;
    }

    internal static string Prompt(string server, (string Tool, string Arguments)? pick, IReadOnlyList<string> tools)
    {
        var call = pick is { } chosen
            ? $"Call the tool \"{chosen.Tool}\" of the MCP server \"{server}\" exactly once" + (chosen.Arguments.Length > 0 ? $" with these arguments: {chosen.Arguments}." : " with the smallest harmless arguments it needs.")
            : $"List the tools of the MCP server \"{server}\" you can see. Do not call any of them.";
        return $"""
            T-Rex connection test. This is a check, not a task.
            Do not read, create or change files. Do not run commands. Do not call any tool that creates, changes, deletes, sends, submits, clicks or types.
            {call}
            Then reply with one line only:
            {OkMarker} <tool name> if the call returned without an error (or, when told only to list tools, if you can see them),
            {FailedMarker} <short reason> if the server or the tool is not available to you or the call failed.
            The server lists these tools: {string.Join(", ", tools.Take(40))}.
            """;
    }

    private static string Reason(string reply)
    {
        var line = reply.Split('\n').Select(item => item.Trim()).FirstOrDefault(item => item.Contains(FailedMarker, StringComparison.Ordinal)) ?? reply.Trim();
        line = line.Replace(FailedMarker, "").Trim();
        return Redactor.Redact(line.Length > 200 ? line[..200] : line.Length == 0 ? "no answer" : line);
    }
}
