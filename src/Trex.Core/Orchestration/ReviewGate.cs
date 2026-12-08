namespace Trex.Core.Orchestration;

/// <summary>
/// What the fresh sensitive review gate concluded. A review by the agent that leads or did the work is never an independent pass: the work
/// may continue, but the state says the work was checked by its author.
/// </summary>
public enum ReviewGate
{
    /// <summary>No reviewer could run, or the review did not pass.</summary>
    Failed,
    /// <summary>An agent that did not do the work reviewed it and passed it.</summary>
    Passed,
    /// <summary>The only reviewer leads or did the work: self-checked, not independently reviewed.</summary>
    SelfChecked,
}

/// <summary>
/// The review states the engine hands to the status text. The wording of each state belongs to the status layer, not to the engine.
/// </summary>
public static class ReviewStatus
{
    public const string SelfChecked = "SelfChecked";

    /// <summary>
    /// No review outcome was recorded for a result that is otherwise output-ready. It is not a review the person
    /// switched off: no setting turns the review off, and "Progress review rounds" at zero still runs one round. The
    /// state says what happened rather than pointing at a setting that cannot produce it.
    /// </summary>
    public const string NotRecorded = "Review Not Recorded";

    /// <summary>The old value, kept so a session stored before the rename still reads correctly.</summary>
    public const string Off = "Review Off";
}
