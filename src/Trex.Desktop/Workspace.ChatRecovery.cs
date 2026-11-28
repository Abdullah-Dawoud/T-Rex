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
    /// NetworkInterface.GetIsNetworkAvailable enumerates every adapter (measured ~220 ms) and was called on the UI thread
    /// every 3 seconds. The answer is now kept up to date by the operating system's change notifications.
    /// </summary>
    internal static class CachedNetwork
    {
        private static int _state = -1; // -1 unknown, 0 offline, 1 online
        private static int _subscribed;

        public static bool IsAvailable()
        {
            if (Interlocked.Exchange(ref _subscribed, 1) == 0)
            {
                NetworkChange.NetworkAvailabilityChanged += (_, e) => Volatile.Write(ref _state, e.IsAvailable ? 1 : 0);
                NetworkChange.NetworkAddressChanged += (_, _) => _ = Task.Run(Probe);
                _ = Task.Run(Probe);
            }
            var state = Volatile.Read(ref _state);
            return state != 0; // unknown counts as online until the first background probe answers
        }

        private static void Probe()
        {
            try { Volatile.Write(ref _state, NetworkInterface.GetIsNetworkAvailable() ? 1 : 0); }
            catch (NetworkInformationException) { }
        }
    }
    internal string DraftQueueReason => Project?.DraftQueueReason ?? State.DraftQueueReason;

    private void SetDraftQueueReason(string reason)
    {
        if (Project is { } project) project.DraftQueueReason = reason;
        else State.DraftQueueReason = reason;
    }

    internal void QueueComposerMessage(string request, string reason)
    {
        State.DraftRequest = request;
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
        State.DraftRequest = "";
        try { ShowSession(message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ReportPersistenceFailure(error); }
        SaveState();
        return true;
    }
}
