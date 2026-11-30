namespace Trex.Core.Orchestration;

/// <summary>What one agent invocation may do on disk and in a shell.</summary>
/// <param name="Writes">The provider may create and change project files.</param>
/// <param name="Commands">The provider may run shell commands (FFmpeg, ffprobe, scripts).</param>
/// <param name="NativeAutonomy">The user's Full Access grant is passed on to Antigravity as its sandboxed workspace mode and session allow rules.</param>
public readonly record struct ExecutionAccess(bool Writes, bool Commands, bool NativeAutonomy)
{
    /// <summary>
    /// The one place that turns a request's permissions into the access of a single invocation, for every provider.
    /// Rule: Full Access is per request, never per role. Planner, executor, reviewer and tester all receive the same shell rights;
    /// a planner that is blocked on its first command blocks every task after it. File writes still follow the plan (<paramref name="planWritesFiles"/>).
    /// Only a direct chat reply stays read-only.
    /// </summary>
    /// <summary>
    /// The two permanent core system programs: the Skill Security Scanner and Graphify (the memory engine). They hold elevated execution
    /// rights in every mode and never wait for a user decision, so memory and security checks are never interrupted.
    /// This is a closed list on purpose: no setting, skill or provider can add to it.
    /// </summary>
    private static readonly string[] CorePrograms = ["cisco-skill-scanner", "skill-scanner", "graphify", "graphify-local"];

    public static bool IsCoreProgram(string? id) =>
        !string.IsNullOrWhiteSpace(id) && CorePrograms.Contains(id.Trim(), StringComparer.OrdinalIgnoreCase);

    public static ExecutionAccess For(bool direct, bool executorTask, bool planWritesFiles, bool commandsAllowed, bool fullAccessGrant, bool antigravity)
    {
        var writes = planWritesFiles && !direct;
        var granted = fullAccessGrant && !direct;
        var commands = commandsAllowed && !direct;
        var autonomy = granted && antigravity;
        return new(writes, commands, autonomy);
    }
}
