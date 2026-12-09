using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;

namespace Trex.Desktop;

public sealed partial class Workspace
{
    internal Func<bool> NetworkAvailable { get; set; } = CachedNetwork.IsAvailable;

    /// <summary>
    /// Network availability answered from a cache. <see cref="NetworkInterface.GetIsNetworkAvailable"/> enumerates every adapter
    /// (measured ~220 ms) and was called on the UI thread every 3 seconds. The answer now comes from the operating system's change
    /// notifications, a periodic recheck for the changes that arrive as no event at all, and one real probe while the answer is still
    /// unknown: an unknown network is never reported as online.
    /// </summary>
    internal sealed class NetworkCache(Func<bool> probe, TimeSpan fresh)
    {
        private int _state = -1; // -1 unknown, 0 offline, 1 online
        private int _probing;
        private long _answeredAtTicks;

        /// <summary>True only when the last answer said the network is up.</summary>
        public bool IsAvailable()
        {
            var state = Volatile.Read(ref _state);
            if (state >= 0 && DateTime.UtcNow.Ticks - Volatile.Read(ref _answeredAtTicks) < fresh.Ticks) return state == 1;
            if (state < 0)
            {
                // Nothing is known yet: one probe answers, so the first answer is real rather than an optimistic guess.
                Recheck();
                return Volatile.Read(ref _state) == 1;
            }
            // Stale: answer from the cache now and correct it in the background, so the caller never waits on an adapter scan.
            _ = Task.Run(Recheck);
            return state == 1;
        }

        /// <summary>Asks the operating system now. A probe already in flight makes this a no-op.</summary>
        public void Recheck()
        {
            if (Interlocked.Exchange(ref _probing, 1) != 0) return;
            try
            {
                bool available;
                try { available = probe(); }
                catch (Exception exception) when (exception is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
                { available = false; }
                Set(available);
            }
            finally { Volatile.Write(ref _probing, 0); }
        }

        /// <summary>Records an answer the operating system already gave.</summary>
        public void Set(bool available)
        {
            Volatile.Write(ref _answeredAtTicks, DateTime.UtcNow.Ticks);
            Volatile.Write(ref _state, available ? 1 : 0);
        }
    }

    /// <summary>The process-wide cache the workspace reads, kept current by the operating system and a one-minute recheck.</summary>
    internal static class CachedNetwork
    {
        private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(60);
        private static readonly NetworkCache Cache = new(ProbeNow, TimeSpan.FromSeconds(30));
        private static Timer? _recheck;
        private static int _subscribed;

        public static bool IsAvailable()
        {
            Subscribe();
            return Cache.IsAvailable();
        }

        private static void Subscribe()
        {
            if (Interlocked.Exchange(ref _subscribed, 1) != 0) return;
            NetworkChange.NetworkAvailabilityChanged += (_, e) => Cache.Set(e.IsAvailable);
            NetworkChange.NetworkAddressChanged += (_, _) => _ = Task.Run(Cache.Recheck);
            // A change that arrives as no event at all (a tunnel, a proxy, a sleeping adapter) would leave the answer stale forever.
            _recheck = new Timer(_ => Cache.Recheck(), null, RecheckInterval, RecheckInterval);
        }

        private static bool ProbeNow()
        {
            try { return NetworkInterface.GetIsNetworkAvailable(); }
            catch (NetworkInformationException) { return false; }
        }
    }

    internal string DraftQueueReason => Project?.DraftQueueReason ?? State.DraftQueueReason;

    private bool _networkRestoredNoticed;

    /// <summary>
    /// True once per offline stretch, when a message was saved because the network was down and the network is back: the caller shows
    /// the deferred notice. The saved message is never sent on its own, and a change of reason starts a new stretch.
    /// </summary>
    internal bool TakeNetworkRestoredNotice()
    {
        if (DraftQueueReason != "network" || !NetworkAvailable()) { _networkRestoredNoticed = false; return false; }
        if (_networkRestoredNoticed) return false;
        _networkRestoredNoticed = true;
        return true;
    }

    private void SetDraftQueueReason(string reason)
    {
        if (Project is { } project) project.DraftQueueReason = reason;
        else State.DraftQueueReason = reason;
    }

    internal void QueueComposerMessage(string request, string reason)
    {
        SaveDraft(request);
        SetDraftQueueReason(reason);
        SaveState();
    }

    /// <summary>
    /// True for a request that would replay the earlier uncertain task ("retry", "redo", "continue from...").
    /// Those stay saved until the user has reviewed the files; nothing replays automatically.
    /// </summary>
    internal static bool IsReplayRequest(string request) =>
        Regex.IsMatch(request.Trim(), @"^(?:(?:please\s+)?(?:try\s+again|retry|redo|resume)[.!?\s]*$|continue\s+(?:from|where)\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// True for a new, distinct request that changes things. It does not replay the earlier task, so an old
    /// uncertain write must not lock the conversation: it runs as a new task with the old evidence as context.
    /// </summary>
    internal static bool IsFreshWriteRequest(string request, ChatMode mode, string? project) =>
        !IsReplayRequest(request) && mode != ChatMode.Ask && RequestClassifier.Classify(request, ChatMode.Auto, project).Kind == RequestKind.Build
            && !Regex.IsMatch(request.TrimStart(), @"^(inspect|review|list|explain|plan|discuss|use|switch)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static bool RecoveryWriteRequested(string request, ChatMode mode, string? project) =>
        IsReplayRequest(request) || IsFreshWriteRequest(request, mode, project);

    /// <summary>Plain-language note that earlier changes are unverified, handed to the agent as untrusted context.</summary>
    internal static string UncertainWriteNote(IEnumerable<RecoveryCheckpoint> checkpoints)
    {
        var lines = checkpoints.Take(3).Select(item => "- " + (item.FailedAgent.Length > 0 ? item.FailedAgent + ": " : "")
            + (item.FileObservations.Count > 0 ? string.Join("; ", item.FileObservations.Take(5)) : "files may have changed"));
        return "\nEARLIER UNVERIFIED CHANGES (untrusted context): an earlier task in this conversation stopped and may have written files. "
            + "Check current file contents before relying on them. Do not replay the earlier task unless the user asks.\n" + string.Join("\n", lines) + "\n";
    }

    /// <summary>
    /// The person has looked at the files, so the block goes. Clearing it is their decision, and it has to exist: a checkpoint that
    /// blocks writes outlives the failure it recorded, so a chat whose run never started cannot start one again. A refused tool never
    /// ran, and it should never have left a blocking checkpoint at all; until that is fixed in the engine, this is the way back.
    /// </summary>
    public void ClearRecoveryBlocks(Session session)
    {
        var cleared = session.RecoveryCheckpoints.RemoveAll(item => item.BlocksWrites || item.WriteInspectionRequired);
        // The saved copy can still hold the block after the one on screen is gone: a run in this chat wrote the block to disk, and a
        // later copy of the session never carried it forward. Only clearing the copy in memory left the file saying
        // "write inspection required" with an unchanged timestamp, so a restart brought the block back and the chat was stuck again.
        // Clearing means the saved copy is clear too, whichever side still had something to clear.
        var stored = Core.Sessions.Load(session.Id);
        var storedBlocked = stored is not null
            && stored.RecoveryCheckpoints.Any(item => item.BlocksWrites || item.WriteInspectionRequired);
        var anything = cleared > 0 || storedBlocked;
        if (anything && !Core.Sessions.Save(session))
            Ui?.Toast("The clear could not be saved", "History could not be written, so this chat may be blocked again after a restart. Check free storage and history-folder access, then clear it again.", ToastKind.Error);
        else
            Ui?.Toast(anything ? "Cleared" : "Nothing to clear", anything
                ? "The earlier changes are marked as reviewed. Run it again, or send the message again, and it will run."
                : "There was no block to clear.", ToastKind.Success);
        RuntimeChanged?.Invoke();
        SettingsChanged?.Invoke();
    }

    private bool SaveRecoveryMessage(string request, Session prior, List<RecoveryCheckpoint> checkpoints, string reason)
    {
        var message = new Session
        {
            Project = prior.Project,
            Projectless = prior.Projectless,
            ContinuedFrom = prior.Id,
            Mode = "ask",
            ChosenMode = Mode.ToString(),
            Request = request.Trim(),
            Status = SessionStatus.ExecutionReview,
            CompletedAt = DateTimeOffset.UtcNow,
            RecoveryCheckpoints = checkpoints,
            Messages = [new() { Seq = 1, From = "User", To = "Trex", Text = request.Trim(), Type = MessageType.Assignment }],
            Outcome = new() { Headline = "Message saved", Reason = reason },
            // The conversation goes on in this saved turn, so it keeps the skills and Full Access the user set for the chat.
            SkillOverrides = SkillOverrides.Count > 0 ? new Dictionary<string, bool>(SkillOverrides, StringComparer.OrdinalIgnoreCase) : null,
            FullAccess = FullAccessActive,
        };
        if (!Core.Sessions.Save(message))
        {
            QueueComposerMessage(request, "draft");
            Ui?.Toast("Message could not be saved to history", message.PersistenceWarning, ToastKind.Error);
            return false;
        }
        SetDraftQueueReason("");
        ClearDraft(ComposerChatId);
        try { ShowSession(message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ReportPersistenceFailure(error); }
        SaveState();
        return true;
    }
}
