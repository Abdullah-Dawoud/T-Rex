using System.Collections.Concurrent;
using System.Text.Json;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
namespace Trex.Core.Memory;

public sealed record HistorySession(string Id, string Title, string ProjectPath, DateTimeOffset CreatedAt, string Coverage, string? SelectedFile = null);
public sealed record HistoryPage(IReadOnlyList<HistorySession> Sessions, string? NextCursor, string Coverage);

/// <summary>Only supported app-server history methods; never resumes or starts a turn.</summary>
public sealed class CodexHistoryReader(Func<string, object, CancellationToken, Task<JsonElement>> rpc)
{
    public async Task<HistoryPage> ListAsync(string project, string? cursor = null, CancellationToken token = default)
    {
        if (cursor?.Length > 4096) throw new ArgumentException("Oversized history cursor.");
        var result = await rpc("thread/list", new { cursor, limit = 100, cwd = project }, token).ConfigureAwait(false);
        var list = OpenCodeExportImporter.Array(result, "data", 100); var sessions = new List<HistorySession>();
        foreach (var thread in list.EnumerateArray())
        {
            var cwd = OpenCodeExportImporter.Text(thread, "cwd", 2048);
            if (!SessionStore.SamePath(project, cwd)) continue;
            sessions.Add(new(OpenCodeExportImporter.Text(thread, "id", 512), OpenCodeExportImporter.Text(thread, "preview", 4096, true), cwd,
                DateTimeOffset.FromUnixTimeSeconds(thread.GetProperty("createdAt").GetInt64()), "Local persisted thread; visible message subset; completeness not guaranteed"));
        }
        var next = result.TryGetProperty("nextCursor", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        if (next == cursor && next is not null) throw new JsonException("Provider repeated its pagination cursor.");
        return new(sessions, next, "At most 100 metadata rows per page; only exact project matches shown");
    }
    public async Task<ImportedConversation> ReadAsync(HistorySession selected, string project, CancellationToken token = default)
    {
        if (!SessionStore.SamePath(project, selected.ProjectPath)) throw new UnauthorizedAccessException("Session belongs to another project.");
        var result = await rpc("thread/read", new { threadId = selected.Id, includeTurns = true }, token).ConfigureAwait(false);
        var thread = OpenCodeExportImporter.Object(result, "thread");
        if (OpenCodeExportImporter.Text(thread, "id", 512) != selected.Id || !SessionStore.SamePath(OpenCodeExportImporter.Text(thread, "cwd", 2048), project)) throw new UnauthorizedAccessException("Provider returned another session/project.");
        var messages = new List<ImportedMessage>(); var ids = new HashSet<string>();
        var characters = 0;
        void Add(JsonElement item)
        {
            var type = OpenCodeExportImporter.Text(item, "type", 128);
            if (type is "contextCompaction" or "compaction") throw new NotSupportedException("Compacted thread coverage is not supported by this reader. Select a snapshot.");
            if (type is not ("userMessage" or "agentMessage")) return;
            var id = OpenCodeExportImporter.Text(item, "id", 512); if (!ids.Add(id)) throw new JsonException("Duplicate thread item ID.");
            var text = type == "agentMessage" ? OpenCodeExportImporter.Text(item, "text", 200000, true)
                : string.Join('\n', OpenCodeExportImporter.Array(item, "content", 1000).EnumerateArray().Where(p => p.TryGetProperty("type", out var t) && t.GetString() == "text").Select(p => OpenCodeExportImporter.Text(p, "text", 200000, true)));
            if (text.Length > 200000 || messages.Count >= 10000) throw new JsonException("Thread exceeds transcript limits.");
            characters += text.Length; if (characters > 2 * 1024 * 1024) throw new JsonException("Normalized thread exceeds 2 MiB.");
            messages.Add(new(id, type == "userMessage" ? "user" : "assistant", text, null));
        }
        var modern = thread.TryGetProperty("historyMode", out var mode) && mode.ValueKind == JsonValueKind.String && mode.GetString() == "paginated";
        if (modern || !thread.TryGetProperty("turns", out _))
        {
            var turns = new HashSet<string>(); string? turnCursor = null; var turnCursors = new HashSet<string>();
            do
            {
                token.ThrowIfCancellationRequested();
                var page = await rpc("thread/turns/list", new { threadId = selected.Id, cursor = turnCursor, limit = 100, sortDirection = "asc", itemsView = "notLoaded" }, token).ConfigureAwait(false);
                foreach (var turn in OpenCodeExportImporter.Array(page, "data", 100).EnumerateArray())
                {
                    var turnId = OpenCodeExportImporter.Text(turn, "id", 512);
                    if (!turns.Add(turnId) || turns.Count > 10000) throw new JsonException("Repeated or oversized thread turns.");
                    string? itemCursor = null; var itemCursors = new HashSet<string>(); var itemCount = 0;
                    do
                    {
                        var items = await rpc("thread/items/list", new { threadId = selected.Id, turnId, cursor = itemCursor, limit = 100, sortDirection = "asc" }, token).ConfigureAwait(false);
                        foreach (var entry in OpenCodeExportImporter.Array(items, "data", 100).EnumerateArray())
                        {
                            if (++itemCount > 10000 || OpenCodeExportImporter.Text(entry, "turnId", 512) != turnId) throw new JsonException("Item does not belong to the selected visible turn.");
                            Add(OpenCodeExportImporter.Object(entry, "item"));
                        }
                        itemCursor = Next(items, itemCursors);
                    } while (itemCursor is not null);
                }
                turnCursor = Next(page, turnCursors);
            } while (turnCursor is not null);
        }
        else foreach (var turn in OpenCodeExportImporter.Array(thread, "turns", 10000).EnumerateArray())
            foreach (var item in OpenCodeExportImporter.Array(turn, "items", 10000).EnumerateArray()) Add(item);
        if (messages.Count == 0) throw new NotSupportedException("No supported persisted message context was returned.");
        return new("codex", selected.Id, selected.Title, selected.CreatedAt, messages, modern ? "App-server paginated visible turns/items text; attachments/tools/reasoning omitted; no pre-compaction history claim" : "App-server thread/read includeTurns compatibility subset; attachments/tools/reasoning omitted; no full-history claim");
    }
    private static string? Next(JsonElement page, HashSet<string> seen)
    {
        if (!page.TryGetProperty("nextCursor", out var next) || next.ValueKind is not (JsonValueKind.Null or JsonValueKind.String)) throw new NotSupportedException("Unsupported pagination response.");
        if (next.ValueKind == JsonValueKind.Null) return null;
        var value = next.GetString()!; if (value.Length > 4096 || !seen.Add(value) || seen.Count > 500) throw new JsonException("Repeated or excessive history pagination.");
        return value;
    }
}

/// <summary>Owned short-lived stdio process through the existing process owner. Explicit home, fixed method allowlist.</summary>
public sealed class CodexHistoryConnection : IAsyncDisposable
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly TaskCompletionSource<ProcessHandle> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task<ProcessResult> _process;
    private readonly SemaphoreSlim _calls = new(1, 1);
    private int _id;
    private bool _initialized;
    public CodexHistoryConnection(ProcessRunner runner, IPlatformService platform, string executable, string selectedHome, string project)
    {
        var env = new Dictionary<string, string?>(platform.ChildEnvironment()) { ["CODEX_HOME"] = Path.GetFullPath(selectedHome) };
        _process = runner.RunAsync(new ProcessRequest { FileName = executable, Arguments = ["app-server"], WorkingDirectory = project, Environment = env,
            KeepStdinOpen = true, Timeout = TimeSpan.FromMinutes(5), Label = "Read selected Codex history", MaxCaptureChars = 2 * 1024 * 1024,
            OnStarted = h => _started.TrySetResult(h), OnStdoutLine = Receive }, _stop.Token);
    }
    private void Receive(string line)
    {
        if (line.Length > 2 * 1024 * 1024) { Fail(new IOException("Codex response exceeds 2 MiB.")); return; }
        try
        {
            using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 64 }); var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var id) || !id.TryGetInt32(out var number) || !_pending.TryRemove(number, out var pending)) return;
            if (root.TryGetProperty("error", out _)) pending.TrySetException(new NotSupportedException("Codex does not support this history request. Use an explicit rollout or snapshot."));
            else if (root.TryGetProperty("result", out var result)) pending.TrySetResult(result.Clone());
            else pending.TrySetException(new JsonException("Missing app-server result."));
        }
        catch (JsonException ex) { Fail(ex); }
    }
    private void Fail(Exception ex) { foreach (var entry in _pending) entry.Value.TrySetException(ex); }
    private async Task<JsonElement> SendAsync(string method, object parameters, CancellationToken token)
    {
        var handle = await _started.Task.WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
        var id = Interlocked.Increment(ref _id); var pending = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = pending;
        try
        {
            handle.WriteStdinLine(JsonSerializer.Serialize(new { id, method, @params = parameters }));
            return await pending.Task.WaitAsync(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
        }
        finally { _pending.TryRemove(id, out _); }
    }
    public async Task<JsonElement> CallAsync(string method, object parameters, CancellationToken token = default)
    {
        if (method is not ("thread/list" or "thread/read" or "thread/turns/list" or "thread/items/list")) throw new UnauthorizedAccessException("Only read-only history methods are permitted.");
        await _calls.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!_initialized)
            {
                await SendAsync("initialize", new { clientInfo = new { name = "tirex-history", version = "1" } }, token).ConfigureAwait(false);
                var handle = await _started.Task.ConfigureAwait(false); handle.WriteStdinLine("{\"method\":\"initialized\"}"); _initialized = true;
            }
            return await SendAsync(method, parameters, token).ConfigureAwait(false);
        }
        finally { _calls.Release(); }
    }
    public async ValueTask DisposeAsync()
    {
        _stop.Cancel(); if (_started.Task.IsCompletedSuccessfully) { _started.Task.Result.CloseStdin(); _started.Task.Result.Kill(); }
        try { await _process.ConfigureAwait(false); } catch (OperationCanceledException) { }
        Fail(new OperationCanceledException("History connection closed.")); _stop.Dispose(); _calls.Dispose();
    }
}

public sealed class OpenCodeHistoryReader(string executable, Func<ProcessRequest, CancellationToken, Task<ProcessResult>> run)
{
    public async Task<HistoryPage> ListAsync(string project, CancellationToken token = default)
    {
        var result = await RunAsync(project, ["session", "list", "--max-count", "100", "--format", "json"], token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(result, new JsonDocumentOptions { MaxDepth = 64 });
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() > 100) throw new NotSupportedException("Unsupported OpenCode session-list shape.");
        var items = new List<HistorySession>();
        foreach (var session in doc.RootElement.EnumerateArray())
        {
            var directory = OpenCodeExportImporter.Text(session, "directory", 2048); if (!SessionStore.SamePath(directory, project)) continue;
            items.Add(new(OpenCodeExportImporter.Text(session, "id", 512), OpenCodeExportImporter.Text(session, "title", 4096, true), directory,
                DateTimeOffset.FromUnixTimeMilliseconds(session.GetProperty("created").GetInt64()), "Selected CLI export; tools and attachments omitted"));
        }
        return new(items, null, "At most the 100 most recent sessions; no claim of exhaustive discovery");
    }
    public async Task<ImportedConversation> ReadAsync(HistorySession selected, string project, CancellationToken token = default)
    {
        if (!SessionStore.SamePath(project, selected.ProjectPath)) throw new UnauthorizedAccessException("Session belongs to another project.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(selected.Id, "^ses_[A-Za-z0-9_-]{1,200}$")) throw new ArgumentException("Invalid OpenCode session ID.");
        var result = await RunAsync(project, ["export", selected.Id], token).ConfigureAwait(false);
        var chat = new OpenCodeExportImporter().Parse(result).Single(); if (chat.OriginalId != selected.Id) throw new JsonException("Export session identity changed.");
        return chat;
    }
    private async Task<string> RunAsync(string project, string[] args, CancellationToken token)
    {
        var result = await run(new ProcessRequest { FileName = executable, Arguments = args, WorkingDirectory = project, Timeout = TimeSpan.FromSeconds(30), Label = "Read selected OpenCode history", MaxCaptureChars = 2 * 1024 * 1024 }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!result.Succeeded || result.OutputTruncated) throw new IOException("OpenCode history request failed, timed out or exceeded limits. No generation was requested.");
        return result.Stdout;
    }
}
