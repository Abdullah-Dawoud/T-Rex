namespace Trex.Core.Sessions;

/// <summary>
/// The one word for how a run ended, from a closed set: Completed, Not finished, Stopped by you, Incomplete. Four screens had
/// their own table for the same states and disagreed: a stopped run was "Cancelled" in one table and "Stopped" in another,
/// an agent that needs a sign-in was "Needs sign-in" in one and "Authentication required" in the next, and one mapping
/// printed the recorded code itself. A screen that wants a word for a state asks here.
/// </summary>
public static class RunOutcomeWords
{
    /// <summary>The four words a run may be given, and the only place they are written down. A screen reads one of these
    /// instead of printing the word itself, so a second table cannot appear beside this one.</summary>
    public const string Completed = "Completed";
    /// <summary>What happened to the request, not a verdict on the person or their words. The recorded code stays "Failed".</summary>
    public const string Failed = "Not finished";
    public const string StoppedByYou = "Stopped by you";
    public const string Incomplete = "Incomplete";
    /// <summary>The person refused an approval. That is their decision about one permission, not a request to stop the run.</summary>
    public const string Declined = "You declined";
    /// <summary>The one sentence for a run the person ended by refusing file changes. The engine stores it as the headline and the result card draws it from the record.</summary>
    public const string DeclinedHeadline = "You declined: file changes were not allowed.";

    /// <summary>
    /// The word for a recorded outcome code. Codes are what the engine records; this never reads a sentence and never prints
    /// a code: an outcome it does not know is called Incomplete, because nothing here may claim a run completed or that the
    /// person stopped it.
    /// </summary>
    public static string For(string code) => code switch
    {
        // Four words for a run: Completed, Not finished, Stopped by you, Incomplete. The detail, where there is one, follows a
        // separator. "Stopped by you" is only ever the person's own act; nothing else may claim it.
        "Ok" or "Complete" or "CompleteWithFallback" or "OutputReadyReviewIncomplete" or "Finished" => Completed,
        "Partial" or "Unverified" or "NoResult" or "Interrupted" => Incomplete,
        "StartFailed" => Failed + " · could not start",
        "TimedOut" => Failed + " · timed out",
        "AuthRequired" => Failed + " · needs sign-in",
        "Failed" or "Error" => Failed,
        "Unavailable" => Failed + " · unavailable",
        "Cancelled" => StoppedByYou,
        "Declined" => Declined,
        "" => Incomplete,
        _ => Incomplete,
    };

    /// <summary>The session's own status, in the same words, so the header and the chip cannot say two things.</summary>
    public static string ForStatus(SessionStatus status) => For(status.ToString());
}
