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
    /// True when the user's whole message asks to continue the unfinished work: "continue", "go on", "keep going", "carry on", "proceed",
    /// "retry", "try again", "resume" and their Arabic forms. This is only a convenience for the user's own short message: it resumes the saved
    /// tasks and never selects a team, skill, tool or install.
    /// </summary>
    internal static bool IsReplayRequest(string request) =>
        Regex.IsMatch(request.Trim(), @"^(?:(?:please|pls|ok(?:ay)?|yes)[,\s]+)?(?:continue|go\s+on|keep\s+going|carry\s+on|proceed|retry|try\s+again|resume|redo|continue\s+(?:from|where)\b.*)(?:\s+(?:please|pls|now))?[.!?\s]*$"
            + @"|^(?:لو\s+سمحت\s+|طيب\s+|يلا\s+)?(?:كمل|كمّل|كملي|أكمل|اكمل|استمر|إستمر|تابع|واصل|كمل\s+الشغل|كمل\s+من\s+وين\s+ما\s+وقفت|كمل\s+من\s+حيث\s+توقفت|أعد\s+المحاولة|اعد\s+المحاولة|حاول\s+مرة\s+ثانية|حاول\s+مره\s+ثانيه|جرب\s+مرة\s+ثانية|استأنف|استانف)(?:\s+(?:لو\s+سمحت|الآن|الان))?[.!؟?\s]*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>
    /// The saved session whose unfinished tasks "continue" resumes: the shown conversation, or the run a saved recovery message followed.
    /// </summary>
    internal Session? ResumeTarget(Session? shown)
    {
        for (var current = shown; current is not null; current = current.ContinuedFrom.Length > 0 ? Core.Sessions.Load(current.ContinuedFrom) : null)
        {
            if (RequestEngine.CanResumeUnfinished(current) || RequestEngine.CanResumePlan(current)) return current;
            // Only a saved message (no run of its own) is skipped; a finished run in between means there is nothing to resume.
            if (current.Status != SessionStatus.ExecutionReview || current.Tasks.Count > 0) return null;
        }
        return null;
    }

    /// <summary>Plain-language note that earlier changes are unverified, handed to the agent as untrusted context.</summary>
    internal static string UncertainWriteNote(IEnumerable<RecoveryCheckpoint> checkpoints)
    {
        var lines = checkpoints.Take(3).Select(item => "- " + (item.FailedAgent.Length > 0 ? item.FailedAgent + ": " : "")
            + (item.FileObservations.Count > 0 ? string.Join("; ", item.FileObservations.Take(5)) : "files may have changed"));
        return "\nEARLIER UNVERIFIED CHANGES (untrusted context): an earlier task in this conversation stopped and may have written files. "
            + "Check current file contents before relying on them. Do not replay the earlier task unless the user asks.\n" + string.Join("\n", lines) + "\n";
    }
}
