namespace Trex.Core.Updates;

/// <summary>
/// When the quiet update check may run, and what one attempt records. The check happens at most every six hours (at start, then while T-Rex stays open), and only a check that completed
/// postpones the next one: a network failure at startup used to record the attempt anyway, which kept T-Rex from checking for a day.
/// </summary>
public static class UpdateCheckSchedule
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    /// <summary>Due when the user allows checks and the last completed check is a day old or older.</summary>
    public static bool IsDue(DateTimeOffset lastCompletedCheck, DateTimeOffset now, bool enabled) =>
        enabled && now - lastCompletedCheck >= Interval;

    /// <summary>
    /// The time to record after an attempt: a check that completed records the attempt, a failed one leaves the earlier time so the next start
    /// tries again.
    /// </summary>
    public static DateTimeOffset AfterAttempt(DateTimeOffset previous, bool completed, DateTimeOffset now) => completed ? now : previous;
}
