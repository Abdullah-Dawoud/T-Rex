namespace Trex.Core.Sessions;

/// <summary>
/// The one word for how a run ended. Four screens had their own table for the same states and disagreed: a stopped run was
/// "Cancelled" in one table and "Stopped" in another, an agent that needs a sign-in was "Needs sign-in" in one and
/// "Authentication required" in the next, and one mapping printed the recorded code itself. A screen that wants a word for
/// a state asks here.
/// </summary>
public static class RunOutcomeWords
{
    /// <summary>
    /// The word for a recorded outcome code. Codes are what the engine records; this never reads a sentence and never prints
    /// a code: an outcome it does not know is said to be recorded rather than shown in CamelCase.
    /// </summary>
    public static string For(string code) => code switch
    {
        "Ok" or "Complete" or "CompleteWithFallback" or "OutputReadyReviewIncomplete" or "Finished" => "Finished",
        "Partial" or "Unverified" => "Partly finished",
        "NoResult" => "No result",
        "StartFailed" => "Could not start",
        "TimedOut" => "Timed out",
        "AuthRequired" => "Needs sign-in",
        "Failed" or "Error" => "Failed",
        // The person stopped it: the word is the act, not a system word for it.
        "Cancelled" => "Stopped",
        "Interrupted" => "Interrupted",
        "Unavailable" => "Unavailable",
        "" => "No result",
        _ => "Recorded",
    };

    /// <summary>The session's own status, in the same words, so the header and the chip cannot say two things.</summary>
    public static string ForStatus(SessionStatus status) => For(status.ToString());
}
