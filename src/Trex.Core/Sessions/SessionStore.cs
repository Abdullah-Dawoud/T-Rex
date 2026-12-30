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
    private const string IndexWarning = "This session was saved, but the history list could not be updated. It is still in history: T-Rex rebuilds the list from the saved files. Check free storage and history-folder access.";

    /// <summary>A serialized copy of a session taken under its lock; written to disk without holding the session.</summary>
    private sealed record Snapshot(Session Session, long Sequence, byte[] Json, SessionSummary Summary, string IndexKey);

    private long _sequence;
    private readonly Dictionary<string, long> _written = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _indexed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingSave> _pending = new(StringComparer.Ordinal);
    private Task _writer = Task.CompletedTask;
    // True from the moment a writer is started until it finds the queue empty. Set and cleared under the _pending lock, so a save
    // queued after the writer's last look always starts a new writer (the writer's Task completes only after it leaves the lock).
    private bool _draining;

    /// <summary>A save waiting for the writer. The session itself is queued, not a serialized copy: building the document is the
    /// expensive part and it belongs to the writer, not to the thread driving the agents.</summary>
    private sealed record PendingSave(Session Session, long Sequence);

    /// <summary>Saves the session and returns once it is on disk. The caller waits, so this one serializes on the caller's thread; it is
    /// the deliberate final write of a request, not the per-transition path.</summary>
    public bool Save(Session session) => Write(Take(session, Interlocked.Increment(ref _sequence)));

    /// <summary>
    /// Queues the session for the background writer. The caller does no serialization at all: the writer builds the document, and when
    /// several saves of one session queue up only the newest is ever serialized, so intermediate states cost nothing.
    /// </summary>
    public void SaveInBackground(Session session)
    {
        _ = FileFor(session.Id); // an invalid id fails on the caller's thread, as before
        var pending = new PendingSave(session, Interlocked.Increment(ref _sequence));
        lock (_pending)
        {
            _pending[session.Id] = pending;
            if (_draining) return;
            _draining = true;
            _writer = Task.Run(DrainPending);
        }
    }

    /// <summary>How many session saves are queued right now (0 when everything queued has been written).</summary>
    public int UnflushedSessions { get { lock (_pending) return _pending.Count; } }

    /// <summary>
    /// Waits until every background save queued so far is written, including a save queued while the flush runs. Returning the
    /// writer task alone was not enough: a save queued after the check started a new writer the caller never waited for.
    /// </summary>
    public async Task FlushAsync()
    {
        while (true)
        {
            Task writer;
            lock (_pending)
            {
                // Only an empty queue with no writer running means everything queued so far is on disk.
                if (_pending.Count == 0 && !_draining) return;
                writer = _writer;
            }
            // The writer logs each save it could not write itself; a fault here must not skip the rest of the queue.
            try { await writer.ConfigureAwait(false); }
            catch (Exception) { }
        }
    }

    /// <summary>
    /// Waits for the queue when the app is closing, bounded so a disk that stops responding cannot hold the window open forever.
    /// False means the queue was still busy when the wait ran out.
    /// </summary>
    public bool FlushForExit(TimeSpan timeout)
    {
        try { return FlushAsync().Wait(timeout); }
        catch (Exception ex) when (ex is AggregateException or ObjectDisposedException or ArgumentOutOfRangeException)
        {
            _log?.Error("session_flush_failed", ex);
            return false;
        }
    }

    private void DrainPending()
    {
        try
        {
            while (true)
            {
                PendingSave[] batch;
                lock (_pending)
                {
                    // Cleared inside the lock with the empty check, so a save queued after the last look always starts a new writer.
                    if (_pending.Count == 0) { _draining = false; return; }
                    batch = _pending.Values.ToArray();
                    _pending.Clear();
                }
                foreach (var pending in batch)
                {
                    try { Write(Take(pending.Session, pending.Sequence)); }
                    catch (Exception ex) { _log?.Error("session_save_failed", ex, new { session = pending.Session.Id }); }
                }
            }
        }
        catch (Exception ex)
        {
            // A writer that dies while marked as draining would drop every later save for the rest of the run.
            lock (_pending) _draining = false;
            try { _log?.Error("session_writer_failed", ex); } catch (Exception) { }
        }
    }

    /// <summary>
    /// Closes a wait a killed run left open. The Activity row draws "Waiting for your approval to change files" from a scheduler_wait status
    /// event, not from the approval record, so resolving only the approval left the row telling a person that someone was still waiting on an
    /// answer nobody could give. A wait is open when it is the last one recorded for its task, the same rule the Activity list draws by.
    /// </summary>
    private static void CloseWaits(Session session)
    {
        foreach (var wait in RuntimeEvents.PendingWaits(session.Events))
            RuntimeEvents.Append(session, new()
            {
                Kind = RuntimeEventKind.Status, Source = RuntimeEventSource.Trex, NativeType = "scheduler_wait", State = "Resolved",
                Title = "Wait ended", Detail = "T-Rex stopped before this wait was answered. Nothing ran.",
                Agent = wait.Agent, TaskId = wait.TaskId,
            });
    }

    /// <summary>
    /// The timeline records the approval it was waiting on in the present tense ("Waiting for your approval to change files") and the session
    /// screen draws that line exactly as it was stored. A session nothing is running any more is not waiting, so the line is rewritten where the
    /// stop is recorded, the same place the status and the approval are.
    /// </summary>
    private static void CloseTimelineWaits(Session session)
    {
        const string waiting = "Waiting for ";
        foreach (var entry in session.Timeline)
            if (entry.Kind == TimelineKind.Approval && entry.Text.StartsWith(waiting, StringComparison.Ordinal))
                entry.Text = "Stopped waiting for " + entry.Text[waiting.Length..];
    }

    /// <summary>
    /// Removes terminal control characters from the text a chat stores and shows. Returns true when something changed, so a read can write
    /// the cleaned session back.
    /// </summary>
    private static bool Sanitize(Session session)
    {
        var changed = false;
        string Clean(string text)
        {
            if (text.Length == 0 || text.IndexOf('\u001b') < 0) return text;
            changed = true;
            return Trex.Core.Runtime.Redactor.StripControl(text);
        }
        if (session.Outcome is { } outcome)
        {
            outcome.Reason = Clean(outcome.Reason);
            outcome.Headline = Clean(outcome.Headline);
        }
        foreach (var entry in session.Timeline) entry.Text = Clean(entry.Text);
        return changed;
    }

    private Snapshot Take(Session session, long sequence)
    {
        lock (session)
        {
            session.UpdatedAt = DateTimeOffset.UtcNow;
            if (string.IsNullOrWhiteSpace(session.Title)) session.Title = MakeTitle(session.Request);
            session.PersistenceWarning = "";
            Sanitize(session);
            var json = JsonSerializer.SerializeToUtf8Bytes(session, Json.Options);
            var summary = ToSummary(session);
            // The index entry changes with status, counts and usage; the save time alone does not justify rewriting the index.
            var saved = summary.UpdatedAt;
            summary.UpdatedAt = default;
            var key = JsonSerializer.Serialize(summary, Json.Options);
            summary.UpdatedAt = saved;
            return new(session, sequence, json, summary, key);
        }
    }

    private bool Write(Snapshot snapshot)
    {
        var (saved, listed) = WriteLocked(snapshot);
        // Set the warning after the store lock is released: a caller may hold the session lock while it waits for the store lock.
        if (!saved) lock (snapshot.Session) snapshot.Session.PersistenceWarning = SaveFailedWarning;
        // The session file is on disk, but the history list lost the entry: say so instead of reporting a clean save.
        else if (!listed) lock (snapshot.Session) snapshot.Session.PersistenceWarning = IndexWarning;
        return saved;
    }

    private (bool Saved, bool Listed) WriteLocked(Snapshot snapshot)
    {
        var id = snapshot.Session.Id;
        lock (_lock)
        {
            // A newer copy of this session is already on disk: an older queued copy must never replace it.
            if (_written.TryGetValue(id, out var newest) && newest >= snapshot.Sequence) return (true, true);
            var written = false;
            try
            {
                Json.WriteFileBytes(FileFor(id), snapshot.Json, ownerOnly: true);
                written = true;
                _written[id] = snapshot.Sequence;
                var listed = true;
                if (!_indexed.TryGetValue(id, out var indexed) || indexed != snapshot.IndexKey)
                {
                    using (LockIndex())
                    {
                        var index = ReadIndex();
                        index.RemoveAll(item => item.Id == id);
                        index.Add(snapshot.Summary);
                        listed = WriteIndex(index);
                    }
                    // Only an entry that reached the file counts as indexed, so the next save retries an index that failed here.
                    if (listed) _indexed[id] = snapshot.IndexKey;
                }
                return (true, listed);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // History must never break a running request (full disk, locked file).
                _log?.Error("session_save_failed", ex, new { session = id });
                return (written, false);
            }
        }
    }

    public Session? Load(string id)
    {
        try
        {
            var path = FileFor(id);
            if (!File.Exists(path) || ReadRecorded(path) is not { } session) return null;
            // A session saved before the escapes were stripped keeps them until something rewrites it. Cleaning on read means the chats that
            // already carry them stop drawing them, without waiting for a new run.
            if (Sanitize(session)) Save(session);
            Trex.Core.Projects.LibraryFolders.Clean(session);
            return session;
        }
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
            // The index is not the only truth: a session file that reached the disk while the index write failed must still be listed.
            if (UnindexedFiles(index) is { Count: > 0 } missing) index = IndexFiles(index, missing);
            // An entry whose file is gone is not a session: the history would show a chat that cannot be opened, and cleanup would keep its
            // snapshot for a conversation that no longer exists. A file that is only out of reach for a moment (a share that is slow to mount)
            // is added back by the scan above as soon as it is visible again, so dropping the entry loses nothing.
            if (GoneFiles(index) is { Count: > 0 } gone) index = ForgetGone(index, gone);
            return index.Where(item => project is null || SamePath(item.Project, project)).Select(RepairTitle).OrderByDescending(item => item.CreatedAt).ToList();
        }
    }

    /// <summary>
    /// A chat saved before the person's words were separated from T-Rex's own revision sentence carries that sentence as its title. The list
    /// reads the person's request from the session instead, so an old chat stops showing the instruction.
    /// </summary>
    private SessionSummary RepairTitle(SessionSummary item)
    {
        if (!RevisionRequest.IsInstruction(item.Title)) return item;
        var session = Load(item.Id);
        if (session is null) return item;
        var title = MakeTitle(session.Request);
        if (RevisionRequest.IsInstruction(title) || title == "Request revision")
            title = session.Messages.Where(message => message.From == "User").Select(message => MakeTitle(message.Text)).FirstOrDefault(text => !RevisionRequest.IsInstruction(text) && text != "Request revision") ?? title;
        item.Title = title;
        return item;
    }

    /// <summary>
    /// Session files on disk that the index does not list. The file name is the session id, so this needs no read of the file.
    /// Callers hold <see cref="_lock"/>.
    /// </summary>
    private List<string> UnindexedFiles(List<SessionSummary> index)
    {
        var missing = new List<string>();
        try
        {
            if (!Directory.Exists(_root)) return missing;
            var listed = index.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var file in Directory.GetFiles(_root, "*.json"))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (id == "index" || listed.Contains(id)) continue;
                missing.Add(id);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Error("session_scan_failed", ex); }
        return missing;
    }

    /// <summary>
    /// Adds the sessions whose files exist but are not in the index, and records the repaired index when it can be written.
    /// Callers hold <see cref="_lock"/>.
    /// </summary>
    private List<SessionSummary> IndexFiles(List<SessionSummary> index, List<string> missing)
    {
        var added = new List<SessionSummary>();
        foreach (var id in missing)
        {
            if (id.Length == 0 || id.Length > 80) continue;
            if (ReadSession(Path.Combine(_root, id + ".json")) is { } session && session.Id.Length > 0) added.Add(ToSummary(session));
        }
        if (added.Count == 0) return index;
        var merged = index.Concat(added).OrderByDescending(item => item.CreatedAt).ToList();
        // Listing must work even when the index cannot be written; the next read retries the repair.
        if (_holdingIndex) WriteIndex(merged);
        else
        {
            try { using (LockIndex()) WriteIndex(merged); }
            catch (SessionIndexBusyException ex) { _log?.Error("session_index_repair_deferred", ex); }
        }
        return merged;
    }

    /// <summary>
    /// Index entries whose session file is not on disk, or whose id cannot name a file at all. The whole check is skipped when the sessions
    /// folder itself is missing, so a profile on a drive that is not mounted right now keeps its history instead of losing it.
    /// Callers hold <see cref="_lock"/>.
    /// </summary>
    private List<string> GoneFiles(List<SessionSummary> index)
    {
        var gone = new List<string>();
        try
        {
            if (!Directory.Exists(_root)) return gone;
            foreach (var item in index)
            {
                string file;
                try { file = FileFor(item.Id); }
                catch (ArgumentException) { gone.Add(item.Id); continue; }
                if (!File.Exists(file)) gone.Add(item.Id);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Error("session_scan_failed", ex); }
        return gone;
    }

    /// <summary>
    /// Drops the entries whose file is gone and records how many, so the history never quietly shrinks without a trace. The index is rewritten
    /// when it can be; listing works either way, and the next listing retries the write. Callers hold <see cref="_lock"/>.
    /// </summary>
    private List<SessionSummary> ForgetGone(List<SessionSummary> index, List<string> gone)
    {
        var ids = gone.ToHashSet(StringComparer.Ordinal);
        var kept = index.Where(item => !ids.Contains(item.Id)).ToList();
        _log?.Write("session_index_dropped", new { count = gone.Count, sessions = gone.Take(20).ToArray() });
        if (_holdingIndex) WriteIndex(kept);
        else
        {
            try { using (LockIndex()) WriteIndex(kept); }
            catch (SessionIndexBusyException ex) { _log?.Error("session_index_drop_deferred", ex); }
        }
        return kept;
    }

    /// <summary>Deletes a session on a worker thread, so a busy history index never blocks the window.</summary>
    public Task<bool> DeleteAsync(string id) => Task.Run(() => Delete(id));

    public bool Delete(string id)
    {
        lock (_pending) _pending.Remove(id);
        bool existed;
        SessionSummary? gone;
        lock (_lock)
        {
            _indexed.Remove(id);
            var file = FileFor(id);
            // Take the index lock first: a busy index then leaves the session file and its index entry as they were.
            using (LockIndex())
            {
                existed = File.Exists(file);
                if (existed) File.Delete(file);
                var index = ReadIndex();
                gone = index.FirstOrDefault(item => item.Id == id);
                if (index.RemoveAll(item => item.Id == id) > 0) WriteIndex(index);
            }
        }
        // Outside the lock: the caller's cleanup can be slow, and it must not block another save.
        if (gone is not null) Deleted?.Invoke(gone);
        return existed;
    }

    /// <summary>
    /// Deletes every session except running ones: a session that is running with a live process, or one the caller knows is
    /// running (in this window or parked in the background). Returns how many were deleted and how many were kept because they run.
    /// </summary>
    public (int Deleted, int Skipped) DeleteAllExceptRunning(IReadOnlyCollection<string> running)
    {
        int deleted = 0, skipped = 0;
        foreach (var item in List())
        {
            if (IsActive(item) || running.Contains(item.Id)) { skipped++; continue; }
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
        List<SessionSummary> deleted = [];
        lock (_lock)
        using (LockIndex())
        {
            var index = ReadIndex().OrderByDescending(LastUsed).ToList();
            var remove = Expired(index, retentionDays, maxSessions);
            // One file that cannot be deleted (read-only, locked, access denied) is logged and kept in the index for the next pass;
            // it never stops the other expired sessions from being removed.
            deleted = [];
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
        }
        // Outside the lock: the caller's cleanup can be slow, and it must not block another save.
        foreach (var item in deleted) Deleted?.Invoke(item);
        return deleted.Count;
    }

    /// <summary>
    /// How many saved sessions the next <see cref="ApplyRetention"/> would delete, so a retention change can state the count before
    /// anything is removed. Deletes nothing.
    /// </summary>
    public int CountExpired(int retentionDays, int maxSessions)
    {
        lock (_lock) return Expired(ReadIndex().OrderByDescending(LastUsed).ToList(), retentionDays, maxSessions).Count;
    }

    /// <summary>The sessions retention would remove, newest first. Callers hold <see cref="_lock"/>.</summary>
    private static List<SessionSummary> Expired(List<SessionSummary> index, int retentionDays, int maxSessions)
    {
        var cutoff = retentionDays > 0 ? DateTimeOffset.UtcNow.AddDays(-retentionDays) : DateTimeOffset.MinValue;
        var active = index.Count(IsActive);
        var room = Math.Max(0, maxSessions - active);
        return index.Where(item => !IsActive(item))
            .Where((item, position) => LastUsed(item) < cutoff || position >= room).ToList();
    }

    /// <summary>
    /// Called with the summary of every session this store deletes, once the session file and its index entry are gone. Storage that belongs
    /// to a session - the Git snapshot reference it left behind - is removed through this, so a deleted session leaves nothing on disk.
    /// </summary>
    public Action<SessionSummary>? Deleted { get; set; }

    /// <summary>How many expired sessions the last <see cref="ApplyRetention"/> could not delete; they are retried on the next pass.</summary>
    public int LastRetentionFailures { get; private set; }

    private static DateTimeOffset LastUsed(SessionSummary item) => item.UpdatedAt > item.CreatedAt ? item.UpdatedAt : item.CreatedAt;

    /// <summary>
    /// A session is active only while it is running and the process that saved it is still alive. A session saved with no status at all, or
    /// one a closed window left marked running, is eligible for cleanup; a status alone is not evidence that anything is running.
    /// </summary>
    private static bool IsActive(SessionSummary item) => item.Status == SessionStatus.Running && OwnerProcessAlive(item.OwnerPid);

    /// <summary>
    /// Whether the recorded process is still there. A platform that cannot answer counts as alive on purpose: leaking a file is cheaper than
    /// deleting the history of a request that is still running.
    /// </summary>
    private static bool OwnerProcessAlive(int pid)
    {
        // The summary carries no process start time, so a recycled pid reads as alive and its session is kept. That is the failure we chose:
        // a leaked file is cheaper than deleting the history of a request that is still running. The interruption path compares start times.
        if (pid <= 0) return false;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }          // no process carries that id
        catch (InvalidOperationException) { return false; }
        catch (Exception ex) when (ex is PlatformNotSupportedException or NotSupportedException or System.ComponentModel.Win32Exception or IOException)
        { return true; }
    }

    /// <summary>
    /// An approval that was open when the app stopped. The stored event can carry no state at all and only a title ("Waiting for your
    /// approval to change files"), so matching on state == "Waiting" alone found nothing and left a chat claiming someone was still being
    /// waited on. An approval with a resolution recorded is not open.
    /// </summary>
    /// <summary>True when the chat records an approval that nothing has answered yet, live run or not.</summary>
    public static bool HasOpenApproval(Session session) => session.Events.Any(item => OpenApproval(item, session));

    private static bool OpenApproval(RuntimeEvent item, Session session)
    {
        if (item.Kind != RuntimeEventKind.ApprovalRequired) return false;
        if (item.NativeId.Length > 0)
            return (item.State.Length == 0 || item.State == "Waiting")
                && !session.Events.Any(resolution => resolution.Kind == RuntimeEventKind.ApprovalUsed && resolution.NativeId == item.NativeId);
        // An approval T-Rex records itself carries no id and no state, and its answer is a second titled event in the same chat. So the ask is
        // open while no later approval event records a decision, and a decision is never itself read as a new ask.
        if (!RuntimeEvents.AsksForApproval(item.Title)) return false;
        var at = session.Events.IndexOf(item);
        return !session.Events.Skip(at + 1).Any(later => later.Kind is RuntimeEventKind.ApprovalRequired or RuntimeEventKind.ApprovalUsed
            && RuntimeEvents.RecordsApprovalDecision(later.Title, later.State));
    }

    /// <summary>
    /// Marks one session that nothing is running any more as interrupted, with the warning and the expired approval the startup pass
    /// records. The startup pass walks the index; a session it misses leaves a chat that looks like it is waiting for an answer nobody can
    /// give, so the screen that opens it can call this too.
    /// </summary>
    public bool MarkStopped(Session session)
    {
        if (!SessionStatusText.IsActive(session.Status)) return false;
        session.Status = SessionStatus.Interrupted;
        // The wait that was open when the run was cut is closed here and counted like any other: a person who sat on an approval prompt and then
        // killed the run lost that time, and the card must be able to say so. Without this the open wait was simply dropped.
        TaskTiming.Complete(session);
        session.Timeline.Add(new TimelineEntry { Kind = TimelineKind.Warning, Text = "T-Rex stopped while this request was running. Nothing was restarted automatically." });
        CloseTimelineWaits(session);
        foreach (var open in session.Events.Where(item => OpenApproval(item, session)).ToArray())
            RuntimeEvents.Resolve(session, open.NativeId, "Expired", "T-Rex stopped before this approval was answered. Nothing ran.",
                open.Title, open.TaskId, open.Provider);
        CloseWaits(session);
        return Save(session);
    }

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
            TaskTiming.Complete(session);
            session.Timeline.Add(new TimelineEntry { Kind = TimelineKind.Warning, Text = "T-Rex stopped while this request was running. Nothing was restarted automatically." });
        CloseTimelineWaits(session);
            // The approval that was open when T-Rex stopped can never be answered now. It is recorded as expired, so no row keeps claiming
            // that someone is being waited on for a session that is already dead.
            foreach (var open in session.Events.Where(item => OpenApproval(item, session)).ToArray())
                RuntimeEvents.Resolve(session, open.NativeId, "Expired", "T-Rex stopped before this approval was answered. Nothing ran.",
                    open.Title, open.TaskId, open.Provider);
            CloseWaits(session);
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
            // This path adds checkpoints outside RequestEngine.Checkpoint, so it trims too: every save writes the whole session, and a
            // session that crashes repeatedly would grow with each crash.
            Trex.Core.Orchestration.RequestEngine.TrimCheckpoints(session.RecoveryCheckpoints);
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
            foreach (var change in session.Changes) builder.AppendLine($"- {(change.Reverted ? "reverted" : change.Kind)}: {change.Path}");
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
        var line = RevisionRequest.PersonsWords(request).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "Request revision";
        return line.Length <= 80 ? line : line[..77] + "...";
    }

    private static SessionSummary ToSummary(Session session) => new()
    {
        Contributions = UsageLedger.IndexContributions(session),
        Team = session.Team,
        ProductionReady = session.Outcome?.ProductionReady == true,
        ReviewStatus = session.Outcome?.ReviewStatus ?? "",
        Id = session.Id, Title = session.Title, Project = session.Project, Projectless = session.Projectless, Status = session.Status, CreatedAt = session.CreatedAt,
        OwnerPid = session.OwnerPid, SnapshotRef = session.SnapshotRef,
        UpdatedAt = session.UpdatedAt, Agents = session.Agents.ToList(), Tasks = session.Tasks.Count, Messages = session.Messages.Count,
        Mode = session.Mode, ContinuedFrom = session.ContinuedFrom, ParentSessionId = session.ParentSessionId, EndedByDenial = session.EndedByDenial, Efficiency = session.Efficiency, Usage = new(session.Usage),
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
                try { Trex.Core.Platform.OwnerOnly.WriteAllText(OwnerPath(path), Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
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

    private bool TryReadIndex(out List<SessionSummary> index, bool logFailure = true)
    {
        index = [];
        try
        {
            if (!File.Exists(IndexPath)) return false;
            index = JsonSerializer.Deserialize<List<SessionSummary>>(EarlierNames.Upgrade(File.ReadAllText(IndexPath)), Json.Options) ?? [];
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            if (logFailure) _log?.Error("session_index_damaged", ex);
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
        // A rebuild never shrinks the history. A session file that could not be read now (damaged, or written by an older build)
        // keeps the entry it already had, and the file itself is never deleted or rewritten.
        var found = list.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        if (TryReadIndex(out var previous, logFailure: false))
            foreach (var item in previous)
            {
                if (item.Id.Length == 0 || found.Contains(item.Id) || !File.Exists(FileFor(item.Id))) continue;
                list.Add(item);
                found.Add(item.Id);
            }
        if (Directory.Exists(_root)) WriteIndex(list);
        return list;
    }

    private List<SessionSummary> ScanSessions()
    {
        var list = new List<SessionSummary>();
        string[] files;
        try
        {
            if (!Directory.Exists(_root)) return list;
            files = Directory.GetFiles(_root, "*.json");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Error("session_scan_failed", ex);
            return list;
        }
        foreach (var file in files)
        {
            if (Path.GetFileName(file) == "index.json") continue;
            if (ReadSession(file) is { } session && session.Id.Length > 0) list.Add(ToSummary(session));
        }
        return list;
    }

    /// <summary>
    /// Reads one session file. A file that cannot be read is logged and remembered in <see cref="UnreadableSessions"/>; it is left on
    /// disk untouched and never dropped from the index, so a damaged transcript is reported instead of silently disappearing.
    /// </summary>
    private Session? ReadSession(string file)
    {
        try
        {
            var session = ReadRecorded(file);
            if (session is null) return null;
            // Sessions written by older builds carry an older schema and are still the user's history: list them as they are.
            if (session.SchemaVersion < Session.CurrentSchema)
                _log?.Write("session_schema_older", new { session = session.Id, schema = session.SchemaVersion });
            return session;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            var id = Path.GetFileNameWithoutExtension(file);
            _log?.Error("session_file_unreadable", ex, new { file = Path.GetFileName(file) });
            lock (_unreadable)
                if (!_unreadable.Contains(id)) _unreadable.Add(id);
            return null;
        }
    }

    /// <summary>
    /// Reads a session and refuses to invent a stage for it. <see cref="Session.Status"/> defaults to Running, the enum's zero value,
    /// so a file that does not record a status would otherwise come back claiming a run that never happened. The store already treats
    /// a session left claiming to run as interrupted; a session with no recorded status says the same thing, from the file itself.
    /// </summary>
    private static Session? ReadRecorded(string path)
    {
        var text = EarlierNames.Upgrade(File.ReadAllText(path));
        var session = JsonSerializer.Deserialize<Session>(text, Json.Options);
        if (session is null) return session;
        if (!Records(text, "status")) session.Status = SessionStatus.Interrupted;
        // The timestamps are initialized to "now" for a session being created. Read back, that initializer would claim the file was written
        // at the moment it was read, so a session with no recorded time is given no time rather than an invented one.
        if (!Records(text, "created_at")) session.CreatedAt = default;
        if (!Records(text, "updated_at")) session.UpdatedAt = default;
        return session;
    }

    /// <summary>Whether the file records a field. A file that is not readable JSON is left to the caller to report.</summary>
    private static bool Records(string text, string field)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind != JsonValueKind.Object
                || document.RootElement.EnumerateObject().Any(property => string.Equals(property.Name, field, StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException) { return true; }
    }

    private readonly List<string> _unreadable = [];

    /// <summary>Session files the last scan could not read. They stay on disk and in the history list, and the UI can report them once.</summary>
    public IReadOnlyList<string> UnreadableSessions
    {
        get { lock (_unreadable) return _unreadable.ToArray(); }
    }

    /// <summary>Writes the index. False when it could not be written; the session files are still the source of truth.</summary>
    private bool WriteIndex(List<SessionSummary> index)
    {
        try { Json.WriteFile(IndexPath, index.OrderByDescending(item => item.CreatedAt).ToList(), ownerOnly: true); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.Error("session_index_save_failed", ex); return false; }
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
