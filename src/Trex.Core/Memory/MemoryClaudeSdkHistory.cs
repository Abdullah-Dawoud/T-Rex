using System.Text.Json;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
namespace Trex.Core.Memory;

/// <summary>Reviewed optional helper for an explicitly selected installed official SDK module. No install/query/resume.</summary>
public sealed class ClaudeSdkHistoryReader(string node, string sdkModule, Func<ProcessRequest, CancellationToken, Task<ProcessResult>> run)
{
    public const string Helper = """
        import {pathToFileURL} from 'node:url';
        const [modulePath, operation, directory, sessionId] = process.argv.slice(1);
        const sdk = await import(pathToFileURL(modulePath).href);
        if (typeof sdk.listSessions !== 'function' || typeof sdk.getSessionMessages !== 'function') throw new Error('Unsupported SDK: readonly session functions required');
        if (operation === 'list') console.log(JSON.stringify(await sdk.listSessions({dir:directory,limit:100,includeWorktrees:false})));
        else if(operation === 'read') console.log(JSON.stringify(await sdk.getSessionMessages(sessionId,{dir:directory,limit:10001,offset:0})));
        else throw new Error('Unsupported history operation');
        """;
    public async Task<HistoryPage> ListAsync(string project, CancellationToken token = default)
    {
        var data = await RunAsync(project, "list", "", token).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 100) throw new NotSupportedException("Unsupported Claude SDK session list.");
        var sessions = new List<HistorySession>();
        foreach (var session in data.EnumerateArray())
        {
            var cwd = OpenCodeExportImporter.Text(session, "cwd", 2048); if (!SessionStore.SamePath(cwd, project)) continue;
            sessions.Add(new(OpenCodeExportImporter.Text(session, "sessionId", 512), OpenCodeExportImporter.Text(session, "summary", 4096, true), cwd,
                DateTimeOffset.FromUnixTimeMilliseconds(session.GetProperty("lastModified").GetInt64()), "Official SDK main transcript text subset; at most 100 session metadata rows; no paid query"));
        }
        return new(sessions, null, "Official SDK read-only functions; unsupported installed SDKs require manual snapshot");
    }
    public async Task<ImportedConversation> ReadAsync(HistorySession session, string project, CancellationToken token = default)
    {
        if (!SessionStore.SamePath(session.ProjectPath, project)) throw new UnauthorizedAccessException("Session belongs to another project.");
        if (!Guid.TryParse(session.Id, out _)) throw new ArgumentException("Claude SDK session must have a UUID.");
        var data = await RunAsync(project, "read", session.Id, token).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 10000) throw new NotSupportedException("Session exceeds 10,000 messages. Select a smaller exported context.");
        var messages = new List<ImportedMessage>(); var ids = new HashSet<string>();
        foreach (var item in data.EnumerateArray())
        {
            if (OpenCodeExportImporter.Text(item, "session_id", 512) != session.Id) throw new JsonException("SDK returned another session.");
            if (item.TryGetProperty("parent_tool_use_id", out var parent) && parent.ValueKind != JsonValueKind.Null) continue;
            var role = OpenCodeExportImporter.Text(item, "type", 32); if (role is not ("user" or "assistant")) throw new JsonException("Unsupported SDK message role.");
            var id = OpenCodeExportImporter.Text(item, "uuid", 512); if (!ids.Add(id)) throw new JsonException("Duplicate SDK message ID.");
            var message = OpenCodeExportImporter.Object(item, "message");
            if (!message.TryGetProperty("content", out var content)) throw new JsonException("Missing SDK message content.");
            var text = content.ValueKind == JsonValueKind.String ? content.GetString()! : content.ValueKind == JsonValueKind.Array
                ? string.Join('\n', content.EnumerateArray().Where(p => p.TryGetProperty("type", out var type) && type.GetString() == "text").Select(p => OpenCodeExportImporter.Text(p, "text", 200000, true)))
                : throw new JsonException("Unsupported SDK message content.");
            if (text.Length > 200000) throw new JsonException("SDK message exceeds text limits.");
            if (text.Length > 0) messages.Add(new(id, role, text, null));
        }
        if (messages.Count == 0) throw new NotSupportedException("No supported SDK transcript text was available.");
        return new("claude-code", session.Id, session.Title, session.CreatedAt, messages, "Official SDK listSessions/getSessionMessages; text only; tools, subagents, attachments omitted; no cloud consumer history access");
    }
    private async Task<JsonElement> RunAsync(string project, string operation, string session, CancellationToken token)
    {
        MemorySelectedFiles.DemandRegular(sdkModule);
        var result = await run(new ProcessRequest { FileName = node, Arguments = ["--input-type=module", "-", Path.GetFullPath(sdkModule), operation, project, session], StdinText = Helper,
            WorkingDirectory = project, Label = "Read selected Claude SDK history", Timeout = TimeSpan.FromSeconds(30), MaxCaptureChars = 2 * 1024 * 1024 }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!result.Succeeded || result.OutputTruncated) throw new NotSupportedException("Claude SDK helper failed or is unsupported. Select an installed official SDK with readonly session functions; no packages were installed.");
        using var doc = JsonDocument.Parse(result.Stdout, new JsonDocumentOptions { MaxDepth = 64 }); return doc.RootElement.Clone();
    }
}
