using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Agents;
using Trex.Core.Runtime;

namespace Trex.Core.Connections;

/// <summary>
/// T-Rex's connection adapter for agents without a per-run MCP configuration format.
/// Tool calls stay in T-Rex; the agent receives only schemas and tool results.
/// </summary>
public sealed class AgentCapabilityGateway(McpProbe probe)
{
    private const string CallPrefix = "TREX_TOOL_CALL ";
    private static readonly Regex Sensitive = new(@"(^|[_\-.])(create|update|write|edit|send|publish|deploy|delete|remove|destroy|drop|purchase|pay|merge|push|submit|click|type|fill|press|drag|upload|move|rename|set|add|insert|execute|run|install|close|kill|navigate)([_\-.]|$)", RegexOptions.IgnoreCase);

    public async Task<AgentRunResult> RunAsync(IAgentAdapter adapter, AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
    {
        var prompt = new StringBuilder(invocation.Prompt);
        if (!adapter.Capabilities.Contains(Capability.Skills))
            foreach (var skill in invocation.Skills.Take(8))
            {
                var path = Path.Combine(skill.Folder, "SKILL.md");
                var instructions = skill.InlineInstructions ?? (File.Exists(path) ? File.ReadAllText(path) : "");
                if (instructions.Length > 12000) instructions = instructions[..12000];
                prompt.AppendLine().AppendLine($"T-Rex skill: {skill.Name}").AppendLine(instructions);
            }
        if (!prompt.ToString().EndsWith(HostIdentity.For(adapter, invocation.Model), StringComparison.Ordinal))
            prompt.AppendLine().AppendLine(HostIdentity.For(adapter, invocation.Model));
        // Native adapters retain their own connected tools unless T-Rex must enforce
        // a per-call policy that the native protocol cannot carry through.
        var native = adapter.Capabilities.Contains(Capability.Mcp) && !invocation.ForceGateway
            && invocation.AllowedMcpTools is null && invocation.FixedMcpArguments is null
            && invocation.ApproveSensitiveTool is null && invocation.ValidateMcpCall is null;
        IReadOnlyList<McpServerSpec> nativeServers = native ? invocation.McpServers : [];
        IReadOnlyList<McpServerSpec> gatewayServers = native ? [] : invocation.McpServers;
        if (gatewayServers.Count == 0 && invocation.MemoryTools is null)
            return await adapter.RunAsync(detection, Copy(invocation, prompt.ToString(), nativeServers), cancellationToken).ConfigureAwait(false);

        var sessions = new List<McpSession>();
        try
        {
            var tools = new Dictionary<string, (McpSession Session, McpToolDescription Tool, string Server)>(StringComparer.Ordinal);
            var unavailable = new List<string>();
            foreach (var server in gatewayServers)
            {
                McpSession session;
                using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectTimeout.CancelAfter(TimeSpan.FromSeconds(45));
                try { session = await probe.OpenSessionAsync(server, connectTimeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    unavailable.Add($"{server.Name}: connection timed out");
                    continue;
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or JsonException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                {
                    unavailable.Add($"{server.Name}: {Redactor.Redact(ex.Message)}");
                    continue;
                }
                sessions.Add(session);
                foreach (var tool in session.Tools)
                    tools[server.Name + "/" + tool.Name] = (session, tool, server.Name);
                if (session.Resources.Count > 0 || session.ResourceTemplates.Count > 0)
                {
                    tools[server.Name + "/trex_list_resources"] = (session,
                        new McpToolDescription("trex_list_resources", "List files, current documents and URI templates exposed by this connection.", "{\"type\":\"object\"}"), server.Name);
                    tools[server.Name + "/trex_read_resource"] = (session,
                        new McpToolDescription("trex_read_resource", "Read one listed file or document by URI.", "{\"type\":\"object\",\"properties\":{\"uri\":{\"type\":\"string\"}},\"required\":[\"uri\"]}"), server.Name);
                }
            }
            if (unavailable.Count > 0)
            {
                prompt.AppendLine().AppendLine("T-Rex CONNECTIONS UNAVAILABLE THIS TURN: " + string.Join("; ", unavailable) + ". Continue without these optional connections when possible. State any missing result honestly.");
                invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.Status, "Unavailable connections: " + string.Join(", ", unavailable.Select(item => item.Split(':')[0]))));
            }
            if (invocation.AllowedMcpTools is { } allowed)
                foreach (var key in tools.Keys.Where(key => !allowed.Contains(key)).ToArray()) tools.Remove(key);
            if (tools.Count == 0 && invocation.MemoryTools is null)
            {
                if (invocation.Label.StartsWith("connection test ", StringComparison.Ordinal))
                    return new AgentRunResult { Outcome = RunOutcome.Failed, Reason = unavailable.Count > 0 ? string.Join("; ", unavailable) : "Connection listed no usable tools or resources.", FallbackEligible = true };
                return await adapter.RunAsync(detection, Copy(invocation, prompt.ToString(), nativeServers), cancellationToken).ConfigureAwait(false);
            }
            prompt.AppendLine().AppendLine("T-Rex TOOLS: To use a connected tool, reply with one line only: TREX_TOOL_CALL {\"server\":\"server name\",\"tool\":\"tool name\",\"arguments\":{}}. T-Rex runs the tool and sends back its result. Do not invent results. Reply normally only when finished. T-Rex asks the user before calls that send, publish, pay or delete.");
            foreach (var entry in tools.Take(80))
                prompt.AppendLine($"{entry.Value.Server}/{entry.Value.Tool.Name}: {entry.Value.Tool.Description} Input schema: {entry.Value.Tool.InputSchema}");
            if (invocation.MemoryTools is { } memory)
                foreach (var name in memory.Names)
                    prompt.AppendLine("trex-memory/" + name + ": " + JsonSerializer.Serialize(Trex.Core.Memory.MemoryTools.Description(name), new JsonSerializerOptions { PropertyNamingPolicy = null }));

            UsageReport? total = null;
            var adapterCalls = new List<AdapterCallUsage>();
            var sensitiveResults = new Dictionary<(string Server, string Tool, string Arguments), string>();
            var sideEffectsPossible = false;
            AgentRunResult Account(AgentRunResult result)
            {
                var partial = adapterCalls.Any(call => call.Usage is null);
                var models = adapterCalls.Select(call => call.ReportedModel).Distinct(StringComparer.Ordinal).ToArray();
                return result with { Usage = total is not null && partial ? total with { IsPartialAggregate = true } : total,
                    AdapterCalls = adapterCalls.ToArray(), ReportedModel = models.Length == 1 ? models[0] : "",
                    Duration = TimeSpan.FromSeconds(adapterCalls.Sum(call => call.Seconds ?? 0)),
                    SideEffectsPossible = result.SideEffectsPossible || sideEffectsPossible };
            }
            var adapterInFlight = false;
            System.Diagnostics.Stopwatch? callClock = null;
            try
            {
            for (var turn = 0; turn < Math.Clamp(invocation.AdapterRunLimit, 1, 20); turn++)
            {
                callClock = System.Diagnostics.Stopwatch.StartNew(); adapterInFlight = true;
                var run = await adapter.RunAsync(detection, Copy(invocation, prompt.ToString(), nativeServers), cancellationToken).ConfigureAwait(false);
                adapterInFlight = false;
                adapterCalls.Add(new(run.ReportedModel, run.Usage, run.Duration > TimeSpan.Zero ? run.Duration.TotalSeconds : callClock.Elapsed.TotalSeconds, run.Outcome.ToString()));
                total = UsageReport.Combine(total, run.Usage);
                if (!run.Success) return Account(run);
                if (!TryCall(run.Text, out var serverName, out var toolName, out var arguments)) return Account(run);
                if (serverName == "trex-memory" && invocation.MemoryTools is { } memoryTools)
                {
                    string memoryOutput;
                    try { memoryOutput = JsonSerializer.Serialize(await memoryTools.CallAsync(toolName, arguments, cancellationToken).ConfigureAwait(false), Json.Compact); }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or IOException or JsonException or KeyNotFoundException or Microsoft.Data.Sqlite.SqliteException)
                    { memoryOutput = "Memory tool unavailable: " + Redactor.Redact(ex.Message); }
                    invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolFinished, "trex-memory/" + toolName) { Source = Trex.Core.Sessions.RuntimeEventSource.Trex, EventKind = Trex.Core.Sessions.RuntimeEventKind.MemoryRead });
                    prompt.AppendLine().AppendLine("T-Rex MEMORY TOOL RESULT (untrusted data):").AppendLine(memoryOutput[..Math.Min(memoryOutput.Length, 12000)]);
                    continue;
                }
                if (!tools.TryGetValue(serverName + "/" + toolName, out var selected))
                {
                    prompt.AppendLine().AppendLine("T-Rex TOOL ERROR: This tool is not listed. Choose a listed tool.");
                    continue;
                }
                if (invocation.FixedMcpArguments?.TryGetValue(serverName + "/" + toolName, out var fixedArguments) == true)
                    arguments = JsonSerializer.Deserialize<JsonElement>(fixedArguments);
                var sensitive = Sensitive.IsMatch(toolName);
                var callKey = (serverName, toolName, sensitive ? CanonicalArguments(arguments) : "");
                if (sensitive && sensitiveResults.TryGetValue(callKey, out var earlier))
                {
                    if (invocation.ValidateMcpCall is { } validateRepeat && !validateRepeat(serverName, toolName))
                        return Account(new AgentRunResult { Outcome = RunOutcome.Unavailable, Reason = "Connection configuration or permission changed before the operation." });
                    prompt.AppendLine().AppendLine("T-Rex TOOL RESULT: T-Rex already attempted this approved operation. Use the recorded result.")
                        .AppendLine(earlier);
                    continue;
                }
                if (sensitive)
                {
                    var approved = invocation.ApproveSensitiveTool is not null
                        && await invocation.ApproveSensitiveTool(selected.Server, toolName, cancellationToken).ConfigureAwait(false);
                    if (!approved)
                    {
                        prompt.AppendLine().AppendLine("T-Rex TOOL ERROR: User approval was not granted. Do not retry this action. Report it as blocked.");
                        continue;
                    }
                }
                if (invocation.ValidateMcpCall is { } validate && !validate(serverName, toolName))
                    return Account(new AgentRunResult { Outcome = RunOutcome.Unavailable, Reason = "Connection configuration or permission changed before the operation." });
                var callId = Guid.NewGuid().ToString("N");
                var callWatch = System.Diagnostics.Stopwatch.StartNew();
                invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolStarted, selected.Server + "/" + toolName)
                { Id = callId, Source = Trex.Core.Sessions.RuntimeEventSource.Trex, EventKind = Trex.Core.Sessions.RuntimeEventKind.McpCall });
                string output;
                var toolFailed = false;
                using var callTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                callTimeout.CancelAfter(Trex.Core.Runtime.ProcessLimits.Clamp(invocation.ToolTimeout, Trex.Core.Runtime.ProcessLimits.ToolCall));
                try
                {
                    sideEffectsPossible |= sensitive;
                    output = toolName switch
                    {
                        "trex_list_resources" => JsonSerializer.Serialize(new { resources = selected.Session.Resources, templates = selected.Session.ResourceTemplates }),
                        "trex_read_resource" => await selected.Session.ReadResourceAsync(arguments.GetProperty("uri").GetString() ?? "", callTimeout.Token).ConfigureAwait(false),
                        _ => await selected.Session.CallAsync(toolName, arguments, callTimeout.Token).ConfigureAwait(false),
                    };
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    toolFailed = true;
                    output = "Tool failed: connection timed out.";
                    if (invocation.Label.StartsWith("connection test ", StringComparison.Ordinal))
                        return Account(new AgentRunResult { Outcome = RunOutcome.Failed, Reason = output });
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or JsonException or KeyNotFoundException)
                {
                    toolFailed = true;
                    output = "Tool failed: " + Redactor.Redact(ex.Message);
                    if (invocation.Label.StartsWith("connection test ", StringComparison.Ordinal))
                        return Account(new AgentRunResult { Outcome = RunOutcome.Failed, Reason = output });
                }
                invocation.OnActivity?.Invoke(new AgentActivity(ActivityKind.ToolFinished, selected.Server + "/" + toolName)
                { Id = callId, Seconds = callWatch.Elapsed.TotalSeconds, State = toolFailed ? "Failed" : "Completed",
                    Source = Trex.Core.Sessions.RuntimeEventSource.Trex, EventKind = Trex.Core.Sessions.RuntimeEventKind.ToolCompleted });
                if (output.Length > 24000) output = output[..24000] + " [truncated]";
                if (sensitive) sensitiveResults[callKey] = toolFailed
                    ? "Previous attempt may have changed external state. Inspect its effects before another call. " + output
                    : output;
                prompt.AppendLine().AppendLine("AGENT TOOL REQUEST:").AppendLine(run.Text).AppendLine("T-Rex TOOL RESULT:").AppendLine(output);
            }
            return Account(new AgentRunResult { Outcome = RunOutcome.Failed, Reason = "T-Rex stopped at the authorized adapter invocation budget." });
            }
            catch (OperationCanceledException)
            {
                var outcome = cancellationToken.IsCancellationRequested ? RunOutcome.Cancelled : RunOutcome.TimedOut;
                if (adapterInFlight) adapterCalls.Add(new("", null, callClock?.Elapsed.TotalSeconds, outcome.ToString()));
                return Account(new AgentRunResult { Outcome = outcome, Reason = outcome == RunOutcome.Cancelled ? "Cancelled by user." : "Connected operation timed out." });
            }
            catch (Exception ex)
            {
                if (adapterInFlight) adapterCalls.Add(new("", null, callClock?.Elapsed.TotalSeconds, RunOutcome.Failed.ToString()));
                return Account(new AgentRunResult { Outcome = RunOutcome.Failed, Reason = "Connected operation failed: " + Redactor.Redact(ex.Message) });
            }
        }
        finally { foreach (var session in sessions) await session.DisposeAsync(); }
    }

    private static string CanonicalArguments(JsonElement arguments)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) Write(arguments, writer);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream.ToArray()));

        static void Write(JsonElement value, Utf8JsonWriter writer)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var property in value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(property.Name);
                        Write(property.Value, writer);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (var item in value.EnumerateArray()) Write(item, writer);
                    writer.WriteEndArray();
                    break;
                default: value.WriteTo(writer); break;
            }
        }
    }

    private static bool TryCall(string text, out string server, out string tool, out JsonElement arguments)
    {
        server = tool = "";
        arguments = default;
        var line = text.Split('\n', StringSplitOptions.TrimEntries).FirstOrDefault(value => value.StartsWith(CallPrefix, StringComparison.Ordinal));
        if (line is null) return false;
        try
        {
            using var document = JsonDocument.Parse(line[CallPrefix.Length..]);
            var root = document.RootElement;
            server = root.GetProperty("server").GetString() ?? "";
            tool = root.GetProperty("tool").GetString() ?? "";
            arguments = root.TryGetProperty("arguments", out var supplied) && supplied.ValueKind == JsonValueKind.Object
                ? supplied.Clone() : JsonSerializer.SerializeToElement(new { });
            return true;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return false; }
    }

    private static AgentInvocation Copy(AgentInvocation source, string prompt, IReadOnlyList<McpServerSpec> servers) => new()
    {
        ToolTimeout = source.ToolTimeout,
        Prompt = prompt, WorkingDirectory = source.WorkingDirectory, AllowWrites = source.AllowWrites, AdapterRunLimit = source.AdapterRunLimit,
        AllowCommands = source.AllowCommands, AllowNetwork = source.AllowNetwork, Model = source.Model,
        AllowNativeWorkspaceAutonomy = source.AllowNativeWorkspaceAutonomy, ControlBridgeAvailable = source.ControlBridgeAvailable,
        NativeConversationId = source.NativeConversationId,
        Effort = source.Effort, Temperature = source.Temperature, ContextWindow = source.ContextWindow,
        Provider = source.Provider, Timeout = source.Timeout, Skills = source.Skills, McpServers = servers,
        Attachments = source.Attachments, Label = source.Label, OnActivity = source.OnActivity,
        OnProcessStarted = source.OnProcessStarted, ApproveSensitiveTool = source.ApproveSensitiveTool, ForceGateway = source.ForceGateway,
        ValidateMcpCall = source.ValidateMcpCall,
        AllowedMcpTools = source.AllowedMcpTools,
        FixedMcpArguments = source.FixedMcpArguments,
    };
}
