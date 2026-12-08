namespace Trex.Core.Orchestration;

/// <summary>
/// The one place the "always confirmed" list is written. Every screen that states it reads these strings, so one screen cannot promise something the
/// others do not, and no screen can promise something no code path enforces. The list is what the effect switches in <c>McpCallPolicy</c> and the
/// approval risk actually stop for; an account change or a key T-Rex has no name for is approved one call at a time rather than claimed as always
/// confirmed, and a command an agent runs in its own shell is not intercepted at all.
/// </summary>
public static class ApprovalPromises
{
    /// <summary>The actions T-Rex stops for, in the words the user reads.</summary>
    public const string List = "payments, sending messages or emails, publishing or submitting, and deleting significant data";

    /// <summary>The same list as one line, for a badge.</summary>
    public const string Badge = "Paying, sending, publishing, uploading or deleting always needs your confirmation";

    /// <summary>The one exception to the promise, on its own so a screen can show it first instead of at the end of a paragraph.</summary>
    public const string Exception = "A command an agent runs in its own shell is the exception: T-Rex does not intercept that shell.";

    /// <summary>The promise in one sentence.</summary>
    public const string Headline = "Always confirmed, in every mode: " + List + ".";

    /// <summary>How T-Rex recognises the actions, and what it cannot promise.</summary>
    public const string Detail =
        "T-Rex recognises these from the tool it is asked to call, so a tool it cannot classify is approved one call at a time instead of being "
        + "assumed safe; that is also how a change T-Rex has no name for, such as an account setting or a key, is treated. It cannot promise it "
        + "recognises every action a tool can take.";

    /// <summary>The promise and how T-Rex recognises it, without the exception.</summary>
    public const string Promise = Headline + " " + Detail;

    /// <summary>The full sentence: the list, how T-Rex recognises it, and the one exception.</summary>
    public const string Full = Promise + " " + Exception;
}
