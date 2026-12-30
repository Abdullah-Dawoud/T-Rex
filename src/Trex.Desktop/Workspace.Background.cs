using Trex.Core.Orchestration;
using Trex.Core.Sessions;

namespace Trex.Desktop;

/// <summary>
/// Parallel chats. Opening another chat, or starting a new one, while a request runs does not stop it: the run is parked.
/// A parked run keeps working, saves its own session and shows a running dot in the chat list. Opening that chat again brings it back to the front.
/// Only the front chat writes to the live view; a parked engine's events are ignored by the view and recorded in its own session.
/// </summary>
public sealed partial class Workspace
{
    private sealed record ParkedRun(RequestEngine Engine, CancellationTokenSource Cancel);
    private readonly Dictionary<string, ParkedRun> _parked = new(StringComparer.Ordinal);

    /// <summary>Conversations that are working now: the one in front and every parked one.</summary>
    public IReadOnlyCollection<string> RunningSessionIds =>
        _parked.Keys.Concat(Engine is { } front ? [front.Session.Id] : Array.Empty<string>()).ToArray();

    public int BackgroundRuns => _parked.Count;

    // Runs that ended since the app started. A chat opened from an earlier day never sends anything by itself.
    private readonly HashSet<string> _endedRuns = new(StringComparer.Ordinal);

    public bool HasLeftOverMessage
    {
        get
        {
            if (IsRunning || Session is not { } session || !_endedRuns.Contains(session.Id)) return false;
            lock (session) return session.LiveMessages.Any(message => !message.Read);
        }
    }

    /// <summary>What the person sent during the run that just ended and no agent read. Taking it out makes it the next message.</summary>
    public string TakeLeftOverMessage()
    {
        if (!HasLeftOverMessage || Session is not { } session) return "";
        List<LiveMessage> left;
        lock (session)
        {
            left = session.LiveMessages.Where(message => !message.Read).ToList();
            foreach (var message in left) session.LiveMessages.Remove(message);
        }
        Core.Sessions.Save(session);
        return string.Join("\n\n", left.Select(message => message.Text));
    }

    /// <summary>The commands the open chat's agents have running now.</summary>
    public IReadOnlyList<Trex.Core.Runtime.RunningCommand> RunningCommands => Engine is { } front && ReferenceEquals(front.Session, Session) ? front.Commands : [];
    public bool StopRunningCommand(string id) => Engine?.StopCommand(id) == true;

    /// <summary>
    /// The chat that is working in the background inside this project folder, or null. One folder runs one agent task at a time, so a second
    /// request in the same folder waits; chats in other folders, and chats without a project (each has its own folder), run in parallel.
    /// </summary>
    internal Session? BackgroundRunInFolder(string projectPath) =>
        FolderRunLock.Holder(_parked.Values.Select(run => run.Engine.Session), projectPath);

    private readonly HashSet<string> _unreadFinished = new(StringComparer.Ordinal);

    /// <summary>Conversations that finished in the background and have not been opened since: the list shows a green dot until the chat is opened.</summary>
    public IReadOnlyCollection<string> UnreadSessionIds => _unreadFinished.ToArray();

    /// <summary>A conversation was renamed on disk: the copies in memory take the name too, so the next save of the open chat cannot bring the old name back.</summary>
    internal void RenameOpenConversation(IEnumerable<string> ids, string title)
    {
        var set = ids.ToHashSet(StringComparer.Ordinal);
        foreach (var turn in Thread.Where(turn => set.Contains(turn.Id))) turn.Title = title;
        if (Session is { } open && set.Contains(open.Id)) open.Title = title;
        foreach (var run in _parked.Values) if (set.Contains(run.Engine.Session.Id)) run.Engine.Session.Title = title;
        SessionChanged?.Invoke();
    }

    /// <summary>Conversations were deleted from storage: if one is on screen the chat is cleared, and no list or setting keeps pointing at it.</summary>
    internal void ForgetDeletedConversations(IEnumerable<string> ids)
    {
        var set = ids.ToHashSet(StringComparer.Ordinal);
        foreach (var id in set) _unreadFinished.Remove(id);
        var onScreen = Session is { } open && set.Contains(open.Id) || Thread.Any(turn => set.Contains(turn.Id));
        if (State.LastChatSessionId.Length > 0 && set.Contains(State.LastChatSessionId)) { State.LastChatSessionId = ""; SaveState(); }
        if (Project is { } project && set.Contains(project.LastSessionId)) { project.LastSessionId = ""; Core.SettingsStore.SaveProject(project); }
        if (onScreen) { if (IsRunning) return; ClearSession(); }
        else SessionChanged?.Invoke();
    }

    /// <summary>Opening a chat clears its green dot (and the dot of every earlier turn of the same conversation).</summary>
    private void MarkRead(Session shown)
    {
        if (_unreadFinished.Count == 0) return;
        _unreadFinished.Remove(shown.Id);
        foreach (var turn in Thread) _unreadFinished.Remove(turn.Id);
    }

    public bool IsLiveSession(string sessionId) =>
        sessionId.Length > 0 && (sessionId == (Session?.Id ?? "") || _parked.ContainsKey(sessionId));

    /// <summary>Moves the running request out of the front. Returns false when nothing was running.</summary>
    private bool ParkRunning()
    {
        // A person can move around their own program. A run that waits for an answer is parked like any other, question and all: the
        // question travels with the parked run and comes back with it, and the row they left says it is waiting. Keeping the chat in
        // front was a crutch for a missing marker, not a feature.
        // A chat waiting for an answer is exactly the chat a person must be able to leave. The guard used to refuse while _answer was
        // set, and _answer is set for as long as a question is open, so the case it was meant to protect was the case it trapped. The
        // question lives in the session, the engine keeps waiting on it, and the parked run is restored with it.
        if (Engine is not { } engine || _cancel is not { } cancel) return false;
        _parked[engine.Session.Id] = new ParkedRun(engine, cancel);
        Engine = null;
        _cancel = null;
        StopDownloadActivity();
        Question = null;
        State.UnfinishedSession = "";
        Core.Log.Write("request_parked", new { session = engine.Session.Id, parked = _parked.Count });
        return true;
    }

    /// <summary>Chats that are waiting for the person's answer: parked runs and the one in front, each with its question kept.</summary>
    public IReadOnlyCollection<string> WaitingSessionIds
    {
        get
        {
            var waiting = _parked.Where(pair => pair.Value.Engine.Session.Question is { Completed: false }).Select(pair => pair.Key).ToList();
            if (Engine?.Session is { } front && front.Question is { Completed: false } && !waiting.Contains(front.Id)) waiting.Add(front.Id);
            return waiting;
        }
    }

    /// <summary>Brings a parked request back to the front. Returns the live session, or null when that chat is not parked.</summary>
    private Session? Unpark(string sessionId)
    {
        if (!_parked.Remove(sessionId, out var run)) return null;
        Engine = run.Engine;
        _cancel = run.Cancel;
        State.UnfinishedSession = run.Engine.Session.Id;
        Question = run.Engine.Session.Question;
        return run.Engine.Session;
    }

    /// <summary>A parked request ended. It is saved already; the list loses its dot and the user hears about it.</summary>
    private bool FinishParked(RequestEngine engine, Session session)
    {
        lock (_runTasks) _runTasks.Remove(engine.Session.Id);
        if (!_parked.Remove(engine.Session.Id, out var run)) return false;
        run.Cancel.Dispose();
        _endedRuns.Add(engine.Session.Id);
        _unreadFinished.Add(engine.Session.Id);
        SessionChanged?.Invoke();
        var title = string.IsNullOrWhiteSpace(session.Title) ? "A conversation" : session.Title;
        // The toast says what the screen says: same production state, same review outcome.
        Ui?.Notify("Finished in the background",
            title + " · " + SessionStatusText.Label(session.Status, session.Outcome?.ProductionReady == true, session.Outcome?.ReviewStatus ?? ""),
            ToastKind.Info, onlyWhenInactive: false);
        return true;
    }

    private void CancelParked()
    {
        foreach (var run in _parked.Values.ToArray()) { try { run.Cancel.Cancel(); } catch (ObjectDisposedException) { } }
    }
}
