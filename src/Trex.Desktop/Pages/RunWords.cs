namespace Trex.Desktop.Pages;

/// <summary>
/// The purpose a run records, in words a person reads. The engine keeps writing and comparing its own labels;
/// a label this does not know is shown as recorded, so a renamed label is visible rather than blank.
/// </summary>
internal static class RunWords
{
    public static string Purpose(string purpose) => purpose switch
    {
        "planning" => "planning the work",
        "the progress review" => "reviewing progress",
        "plan repair" => "repairing the plan",
        "the answer" => "writing the answer",
        "the reply" => "writing the reply",
        "the plan" => "writing the plan",
        "video evidence review" => "reviewing the video evidence",
        "fresh sensitive review" => "an independent review",
        "a message" => "answering a message",
        _ => purpose,
    };

    /// <summary>
    /// What the memory search was looking for, in words. The store records the four it decides between plus general;
    /// a value this does not know is shown as recorded.
    /// </summary>
    public static string Intent(string intent) => intent switch
    {
        "decision" => "looking up a decision",
        "continuation" => "continuing earlier work",
        "code" => "finding where something is in the code",
        "preference" => "looking up a preference",
        "general" => "answering the request",
        _ => intent,
    };

    /// <summary>The outcome a run records, in words. A value this does not know is shown as recorded.</summary>
    public static string Outcome(string outcome) => outcome switch
    {
        "Ok" => "Finished",
        "NoResult" => "No result",
        "StartFailed" => "Could not start",
        "TimedOut" => "Timed out",
        "AuthRequired" => "Needs sign-in",
        "Failed" => "Failed",
        "Cancelled" => "Cancelled",
        "Unavailable" => "Unavailable",
        _ => outcome,
    };
}
