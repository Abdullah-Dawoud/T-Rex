using System.Text.RegularExpressions;

namespace Trex.Core.Sessions;

/// <summary>
/// The number a person sees for a task, in one place. The engine's sentences, the plan's dependency line and the
/// execution table all read it from here, so one task cannot carry two numbers on the same screen.
/// </summary>
public static class TaskNumber
{
    /// <summary>
    /// "#" and the task id's trailing digits, or the id unchanged when it has none. This is the rule the engine's
    /// sentences have always used, kept identical so every sentence it prints stays exactly as it was.
    /// </summary>
    public static string Of(string taskId) =>
        taskId.StartsWith("task-", StringComparison.Ordinal)
        && int.TryParse(taskId[5..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? "#" + number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : taskId;
}
