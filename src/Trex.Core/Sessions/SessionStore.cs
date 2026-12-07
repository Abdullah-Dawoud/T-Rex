using System.Text;
using System.Text.Json;
using Trex.Core.Runtime;

namespace Trex.Core.Sessions;

public sealed record SearchHit(string SessionId, string SessionTitle, string Project, string Where, string Snippet, DateTimeOffset At);

/// <summary>
/// Session history on disk: one JSON file per session plus a small index for
/// fast listing. Everything stays local.
/// </summary>
public sealed class SessionStore
{
    private readonly string _root;
    private readonly TrexLog? _log;
    private readonly object _lock = new();

    public SessionStore(string root, TrexLog? log = null)
    {
        _root = root;
        _log = log;
    }

    private string IndexPath => Path.Combine(_root, "index.json");
    private string FileFor(string id) => Path.Combine(_root, SafeId(id) + ".json");

    private static string SafeId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 80 || id.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')))
            throw new ArgumentException("Invalid session id.");
        return id;
    }

    private const string SaveFailedWarning = "History could not be saved. Keep this window open, check free storage and history-folder access, then retry saving.";

    /// <summary>A serialized copy of a session taken under its lock; written to disk without holding the session.</summary>
    private sealed record Snapshot(Session Session, long Sequence, byte[] Json, SessionSummary Summary, string IndexKey);

    private long _sequence;
    private readonly Dictionary<string, long> _written = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _indexed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Snapshot> _pending = new(StringComparer.Ordinal);
    private Task _writer = Task.CompletedTask;
    // True from the moment a writer is started until it finds the queue empty. Set and cleared under the _pending lock, so a save
    // queued after the writer's last look always starts a new writer (the writer's Task completes only after it leaves the lock).
    private bool _draining;

    /// <summary>Saves the session and returns once it is on disk.</summary>
    public bool Save(Session session) => Write(Take(session));

    /// <summary>
    /// Saves the session from a background writer. Only the serialization runs on the caller's thread; the disk writes do not
    /// hold the session lock, and when several saves of one session queue up only the newest is written.
    /// </summary>
    public void SaveInBackground(Session session)
    {
        var snapshot = Take(session);
        lock (_pending)
        {
            _pending[snapshot.Session.Id] = snapshot;
            if (_draining) return;
            _draining = true;
            _writer = Task.Run(DrainPending);
        }
    }

    /// <summary>Waits until every background save queued so far has been written.</summary>
    public Task FlushAsync()
    {
        lock (_pending) return _writer;
    }

    private void DrainPending()
    {
        while (true)
        {
            Snapshot[] batch;
            lock (_pending)
            {
                if (_pending.Count == 0) { _draining = false; return; }
                batch = _pending.Values.ToArray();
                _pending.Clear();
            }
            foreach (var snapshot in batch)
            {
                try { Write(snapshot); }
                catch (Exception ex) { _log?.Error("session_save_failed", ex, new { session = snapshot.Session.Id }); }
            }
        }
    }

    private Snapshot Take(Session session)
    {
        _ = FileFor(session.Id); // an invalid id fails on the caller's thread, as before
        lock (session)
        {
            session.UpdatedAt = DateTimeOffset.UtcNow;
            if (string.IsNullOrWhiteSpace(session.Title)) session.Title = MakeTitle(session.Request);
            session.PersistenceWarning = "";
            var json = JsonSerializer.SerializeToUtf8Bytes(session, Json.Options);
            var summary = ToSummary(session);
            // The index entry changes with status, counts and usage; the save time alone does not justify rewriting the index.
            var saved = summary.UpdatedAt;
            summary.UpdatedAt = default;
            var key = JsonSerializer.Serialize(summary, Json.Options);
            summary.UpdatedAt = saved;
            return new(session, Interlocked.Increment(ref _sequence), json, summary, key);
        }
    }

    private bool Write(Snapshot snapshot)
    {
        var saved = WriteLocked(snapshot);
        // Set the warning after the store lock is released: a caller may hold the session lock while it waits for the store lock.
        if (!saved) lock (snapshot.Session) snapshot.Session.PersistenceWarning = SaveFailedWarning;
        return saved;
    }

    private bool WriteLocked(Snapshot snapshot)
    {
        var id = snapshot.Session.Id;
        lock (_lock)
        {
            // A newer copy of this session is already on disk: an older queued copy must never replace it.
            if (_written.TryGetValue(id, out var newest) && newest >= snapshot.Sequence) return true;
            try
            {
                Json.WriteFileBytes(FileFor(id), snapshot.Json, ownerOnly: true);
                _written[id] = snapshot.Sequence;
                if (!_indexed.TryGetValue(id, out var indexed) || indexed != snapshot.IndexKey)
                {
                    using (LockIndex())
                    {
                        var index = ReadIndex();
                        index.RemoveAll(item => item.Id == id);
                        index.Add(snapshot.Summary);
                        WriteIndex(index);
                    }
                    _indexed[id] = snapshot.IndexKey;
                }
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // History must never break a running request (full disk, locked file).
                _log?.Error("session_save_failed", ex, new { session = id });
                return false;
            }
        }
    }

    public Session? Load(string id)
    {
        try { return Json.ReadFile<Session>(FileFor(id)); }
        catch (Exception ex) when (ex is JsonException or IOException or ArgumentException)
        {
            _log?.Error("session_load_failed", ex, new { session = id });
            return null;
        }
    }

    public IReadOnlyList<SessionSummary> List(string? project = null)
    {
        lock (_lock)
        {
            var index = ReadIndex();
            return index.Where(item => project is null || SamePath(item.Project, project)).OrderByDescending(item => item.CreatedAt).ToList();
        }
    }

    /// <summary>Deletes a session on a worker thread, so a busy history index never blocks the window.</summary>
    public Task<bool> DeleteAsync(string id) => Task.Run(() => Delete(id));

    public bool Delete(string id)
    {
        lock (_pending) _pending.Remove(id);
        lock (_lock)
        {
            _indexed.Remove(id);
            var file = FileFor(id);
            // Take the index lock first: a busy index then leaves the session file and its index entry as they were.
            using (LockIndex())
            {
                var existed = File.Exists(file);
                if (existed) File.Delete(file);
                var index = ReadIndex();
                if (index.RemoveAll(item => item.Id == id) > 0) WriteIndex(index);
                return existed;
            }
        }
    }

    /// <summary>
    /// Deletes every session except running ones: a session whose recorded status is active, or one the caller knows is
    /// running (in this window or parked in the background). Returns how many were deleted and how many were kept because they run.
    /// </summary>
    public (int Deleted, int Skipped) DeleteAllExceptRunning(IReadOnlyCollection<string> running)
    {
        int deleted = 0, skipped = 0;
        foreach (var item in List())
        {
            if (SessionStatusText.IsActive(item.Status) || running.Contains(item.Id)) { skipped++; continue; }
            Delete(item.Id);
            deleted++;
        }
        return (deleted, skipped);
    }

    /// <summary>
    /// Deletes sessions not used within the retention period or beyond the maximum count. Age is measured from the last update, so a
    /// conversation started long ago and continued recently is kept. Running sessions are always kept and count toward the maximum, so
    /// at most <paramref name="maxSessions"/> sessions remain unless more than that are running.
    /// </summary>
    public int ApplyRetention(int retentionDays, int maxSessions)
    {
        lock (_lock)
        using (LockIndex())
        {
            var index = ReadIndex().OrderByDescending(LastUsed).ToList();
            var cutoff = retentionDays > 0 ? DateTimeOffset.UtcNow.AddDays(-retentionDays) : DateTimeOffset.MinValue;
            var active = index.Count(item => SessionStatusText.IsActive(item.Status));
            var room = Math.Max(0, maxSessions - active);
            var remove = index.Where(item => !SessionStatusText.IsActive(item.Status))
                .Where((item, position) => LastUsed(item) < cutoff || position >= room).ToList();
            // One file that cannot be deleted (read-only, locked, access denied) is logged and kept in the index for the next pass;
            // it never stops the other expired sessions from being removed.
            var deleted = new List<SessionSummary>();
            foreach (var item in remove)
            {
                try { File.Delete(FileFor(item.Id)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    _log?.Error("session_retention_delete_failed", ex, new { session = item.Id });
                    continue;
                }
                _indexed.Remove(item.Id);
                deleted.Add(item);
            }
            LastRetentionFailures = remove.Count - deleted.Count;
            if (deleted.Count > 0) WriteIndex(index.Except(deleted).ToList());
            return deleted.Count;
        }
    }

    /// <summary>How many expired sessions the last <see cref="ApplyRetention"/> could not delete; they are retried on the next pass.</summary>
    public int LastRetentionFailures { get; private set; }

    private static DateTimeOffset LastUsed(SessionSummary item) => item.UpdatedAt > item.CreatedAt ? item.UpdatedAt : item.CreatedAt;

    /// <summary>Marks sessions left "running" by a crash as interrupted. They are never restarted automatically.</summary>
    public IReadOnlyList<string> MarkInterrupted()
    {
        var interrupted = new List<string>();
        foreach (var summary in List().Where(item => SessionStatusText.IsActive(item.Status)))
        {
            if (Load(summary.Id) is not { } session) continue;
            // Another T-Rex process (the desktop app or a terminal) may be running it right now.
            if (IsOwnerAlive(session)) continue;
            session.Status = SessionStatus.Interrupted;
            session.Timeline.Add(new TimelineEntry { Kind = TimelineKind.Warning, Text = "T-Rex stopped while this request was running. Nothing was restarted automatically." });
            var dispatched = session.Dispatches.Select(dispatch => dispatch.TaskId).Concat(session.Runs.Select(run => run.TaskId))
                .ToHashSet(StringComparer.Ordinal);
            foreach (var task in session.Tasks.Where(task => task.State is TaskState.Queued or TaskState.Waiting or TaskState.Starting or TaskState.Running or TaskState.Verifying))
            {
                task.QueuedAtInterruption = task.State is TaskState.Queued or TaskState.Waiting
                    && task.Attempts == 0 && !dispatched.Contains(task.Id);
                if (!task.QueuedAtInterruption && task.NeedsWrite)
                    session.RecoveryCheckpoints.Add(new RecoveryCheckpoint
                    {
                        TaskId = task.Id, FailedAgent = task.Agent, WriteInspectionRequired = true, StateRecorded = true,
                        State = "Blocked: interrupted write", Reason = "T-Rex stopped before the task reported completion.",
                        NextAction = "Inspect the files and recorded tool activity before attempting any write again.",
                    });
                task.State = TaskState.Cancelled;
                task.Error = "Interrupted: T-Rex stopped.";
                if (task.Contract is { } contract)
                {
                    contract.State = "Interrupted";
                    contract.CompletionEvidence = task.QueuedAtInterruption
                        ? "No task dispatch recorded. Explicit continuation is available."
                        : "T-Rex stopped before recording task completion.";
                }
            }
            session.Outcome = new Outcome
            {
                Headline = "T-Rex stopped during this request.",
                Reason = "Saved task history and recorded outputs are available.",
                Tasks = session.Tasks.Count,
                Done = session.Tasks.Count(task => task.State == TaskState.Done),
            };
            Save(session);
            interrupted.Add(session.Id);
        }
        return interrupted;
    }

    private static bool IsOwnerAlive(Session session)
    {
        if (session.OwnerPid <= 0) return false;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(session.OwnerPid);
            if (process.HasExited) return false;
            return Math.Abs((new DateTimeOffset(process.StartTime) - session.OwnerStarted).TotalSeconds) < 2;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return false; }
    }

    /// <summary>Local full-text search over session requests, messages and results.</summary>
    /// <summary>
    /// Searches every saved session's request, messages and result. This reads each session file, so interactive callers run it off the UI
    /// thread and cancel it when the query changes.
    /// </summary>
    public IReadOnlyList<SearchHit> Search(string query, int maxHits = 100, CancellationToken cancellationToken = default)
    {
        var hits = new List<SearchHit>();
        if (string.IsNullOrWhiteSpace(query)) return hits;
        foreach (var summary in List())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (hits.Count >= maxHits) break;
            if (Load(summary.Id) is not { } session) continue;
            void Check(string where, string text, DateTimeOffset at)
            {
                var position = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (position < 0 || hits.Count >= maxHits) return;
                var start = Math.Max(0, position - 60);
                var end = Math.Min(text.Length, position + query.Length + 60);
                var snippet = (start > 0 ? "..." : "") + text[start..end].Replace('\n', ' ') + (end < text.Length ? "..." : "");
                hits.Add(new SearchHit(session.Id, session.Title, session.Project, where, snippet, at));
            }
            Check("Request", session.Request, session.CreatedAt);
            foreach (var message in session.Messages) Check($"{message.From} to {message.To}", message.Text, message.At);
            if (session.Outcome is { } outcome) Check("Result", string.Join("\n", outcome.Results.Prepend(outcome.Reason)), session.UpdatedAt);
        }
        return hits;
    }

    public static string ExportMarkdown(Session session)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"# {session.Title}").AppendLine();
        builder.AppendLine($"- Project: {(session.Projectless ? "None (chat)" : session.Project)}");
        builder.AppendLine($"- Started: {session.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm}");
        builder.AppendLine($"- Status: {SessionStatusText.Label(session.Status, session.Outcome?.ProductionReady == true)}");
        builder.AppendLine($"- Agents: {string.Join(", ", session.Agents)}").AppendLine();
        builder.AppendLine("## Request").AppendLine().AppendLine(session.Request).AppendLine();
        if (session.Outcome is { } outcome)
        {
            builder.AppendLine("## Result").AppendLine().AppendLine(outcome.Headline);
            if (outcome.Reason.Length > 0) builder.AppendLine().AppendLine(outcome.Reason);
            if (outcome.Verification.Length > 0) builder.AppendLine().AppendLine("Verification: " + outcome.Verification);
            foreach (var line in outcome.WhatHappened) builder.AppendLine("- " + line);
            builder.AppendLine();
        }
        if (session.Tasks.Count > 0)
        {
            builder.AppendLine("## Tasks").AppendLine();
            foreach (var task in session.Tasks) builder.AppendLine($"- {task.Id} ({task.Agent}): {task.Label} - {task.State}");
            builder.AppendLine();
        }
        builder.AppendLine("## Timeline").AppendLine();
        foreach (var entry in session.Timeline) builder.AppendLine($"- {entry.At.ToLocalTime():HH:mm:ss} {entry.Text}");
        if (session.Changes.Count > 0)
        {
            builder.AppendLine().AppendLine("## Changed files").AppendLine();
            foreach (var change in session.Changes) builder.AppendLine($"- {change.Kind}: {change.Path}");
        }
        if (session.RecoveryCheckpoints.Count > 0)
        {
            builder.AppendLine().AppendLine("## Recovery checkpoints");
            foreach (var checkpoint in session.RecoveryCheckpoints.TakeLast(10))
                builder.AppendLine($"- {checkpoint.Availability}: {checkpoint.FailedAgent} -> {checkpoint.NextAgent}; {checkpoint.State}. {checkpoint.NextAction}");
        }
        return Redactor.Redact(builder.ToString());
    }

    public static string MakeTitle(string request)
    {
        var line = request.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "Request";
        return line.Length <= 80 ? line : line[..77] + "...";
    }

    private static SessionSummary ToSummary(Session session) => new()
    {
        Contributions = UsageLedger.IndexContributions(session),
        Team = session.Team,
        ProductionReady = session.Outcome?.ProductionReady == true,
        Id = session.Id, Title = session.Title, Project = session.Project, Projectless = session.Projectless, Status = session.Status, CreatedAt = session.CreatedAt,
        UpdatedAt = session.UpdatedAt, Agents = session.Agents.ToList(), Tasks = session.Tasks.Count, Messages = session.Messages.Count,
        Mode = session.Mode, ContinuedFrom = session.ContinuedFrom, Efficiency = session.Efficiency, Usage = new(session.Usage),
    };

    /// <summary>Summary for one session file (used for sessions indexed before T-Rex 2.3, which lack usage).</summary>
    public SessionSummary? Summarize(string id) => Load(id) is { } session ? ToSummary(session) : null;

    /// <summary>
    /// The in-process lock cannot stop the desktop app and a terminal run from rewriting the index at the same moment,
    /// which would drop one session from the list. This lock file serializes the read-change-write across processes.
    /// </summary>
    private IndexLock LockIndex()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "index.lock");
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                // FileShare.None is the only share mode that locks exclusively on macOS and Linux as well as on Windows.
                var held = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                // The holder's process id goes into a second file, which a waiting process can read while the lock is held.
                try { File.WriteAllText(OwnerPath(path), Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                _holdingIndex = true;
                return new IndexLock(this, held);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (waited.Elapsed >= IndexLockTimeout) throw new SessionIndexBusyException(IndexHolder(path), ex);
                Thread.Sleep(25);
            }
        }
    }

    // True while this store holds index.lock. Only read and changed under the in-process lock (_lock).
    private bool _holdingIndex;

    private sealed class IndexLock(SessionStore store, FileStream file) : IDisposable
    {
        public void Dispose()
        {
            store._holdingIndex = false;
            file.Dispose();
        }
    }

    /// <summary>How long a save or delete waits for another T-Rex process to finish updating the history index.</summary>
    internal static TimeSpan IndexLockTimeout { get; set; } = TimeSpan.FromSeconds(5);

    private static string OwnerPath(string lockPath) => lockPath + ".owner";

    /// <summary>The process holding the index lock, for the error message: "T-Rex (process 1234)", or a general description.</summary>
    private static string IndexHolder(string path)
    {
        try
        {
            using var reader = new FileStream(OwnerPath(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var text = new StreamReader(reader);
            if (int.TryParse(text.ReadToEnd().Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var pid) && pid > 0)
            {
                try
                {
                    using var process = System.Diagnostics.Process.GetProcessById(pid);
                    return $"{process.ProcessName} (process {pid})";
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return $"process {pid}"; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return "another T-Rex window or terminal run";
    }

    /// <summary>The index; a missing or damaged one is rebuilt from the session files. Callers hold <see cref="_lock"/>.</summary>
    private List<SessionSummary> ReadIndex()
    {
        if (TryReadIndex(out var index)) return index;
        if (_holdingIndex) return RebuildLocked();
        try
        {
            // The repair write takes the cross-process lock too, so it never lands inside another process's read-change-write.
            using (LockIndex())
                // Another process may have repaired the index while this one waited.
                return TryReadIndex(out index) ? index : RebuildLocked();
        }
        catch (SessionIndexBusyException ex)
        {
            // Another process is busy with the index: list from the session files and leave the repair to the next writer.
            _log?.Error("session_index_repair_deferred", ex);
            return ScanSessions();
        }
    }

    private bool TryReadIndex(out List<SessionSummary> index)
    {
        index = [];
        try
        {
            if (!File.Exists(IndexPath)) return false;
            index = JsonSerializer.Deserialize<List<SessionSummary>>(File.ReadAllText(IndexPath), Json.Options) ?? [];
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _log?.Error("session_index_damaged", ex);
            return false;
        }
    }

    /// <summary>Rebuilds the index from the session files (used by Repair and after damage), holding the cross-process index lock.</summary>
    public List<SessionSummary> RebuildIndex()
    {
        lock (_lock)
        {
            if (_holdingIndex) return RebuildLocked();
            using (LockIndex()) return RebuildLocked();
        }
    }

    private List<SessionSummary> RebuildLocked()
    {
        var list = ScanSessions();
        if (Directory.Exists(_root)) WriteIndex(list);
        return list;
    }

    private List<SessionSummary> ScanSessions()
    {
        var list = new List<SessionSummary>();
        if (!Directory.Exists(_root)) return list;
        foreach (var file in Directory.GetFiles(_root, "*.json"))
        {
            if (Path.GetFileName(file) == "index.json") continue;
            try
            {
                var session = JsonSerializer.Deserialize<Session>(File.ReadAllText(file), Json.Options);
                if (session is { SchemaVersion: >= 2 } && session.Id.Length > 0) list.Add(ToSummary(session));
            }
            catch (Exception ex) when (ex is JsonException or IOException) { }
        }
        return list;
    }

    private void WriteIndex(List<SessionSummary> index)
    {
        try { Json.WriteFile(IndexPath, index.OrderByDescending(item => item.CreatedAt).ToList(), ownerOnly: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Error("session_index_save_failed", ex); }
    }

    public static bool SamePath(string a, string b)
    {
        // A projectless record is not a path and must never match an authorized project scope.
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        try
        {
            return string.Equals(Path.GetFullPath(a).TrimEnd('/', '\\'), Path.GetFullPath(b).TrimEnd('/', '\\'),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}

/// <summary>The session history index stayed locked by another process for longer than the wait allows.</summary>
public sealed class SessionIndexBusyException(string holder, Exception inner)
    : IOException($"Session history is being updated by {holder}. Wait a moment and try again; if it stays busy, close that program.", inner)
{
    public string Holder { get; } = holder;
}
