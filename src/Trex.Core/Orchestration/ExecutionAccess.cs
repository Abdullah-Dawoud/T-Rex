namespace Trex.Core.Orchestration;

/// <summary>What one agent invocation may do on disk and in a shell.</summary>
/// <param name="Writes">The provider may create and change project files.</param>
/// <param name="Commands">The provider may run shell commands (scripts, installed programs).</param>
/// <param name="NativeAutonomy">The user's Full Access grant is passed on to Antigravity as its sandboxed workspace mode and session allow rules.</param>
/// <param name="AnyCommand">Any shell command, not only <see cref="CommandPolicy"/>'s list. Only Full Access grants it.</param>
public readonly record struct ExecutionAccess(bool Writes, bool Commands, bool NativeAutonomy, bool AnyCommand = false)
{
    /// <summary>
    /// The one place that turns a request's permissions into the access of a single invocation, for every provider.
    /// Rule: Full Access is per request, never per role. Planner, executor, reviewer and tester all receive the same shell rights;
    /// a planner that is blocked on its first command blocks every task after it. File writes still follow the plan (<paramref name="planWritesFiles"/>).
    /// Only a direct chat reply stays read-only.
    /// </summary>
    /// <summary>
    /// The only exemption from host approvals: the exact executable T-Rex installed for a core program (Skill Security Scanner, Graphify),
    /// with the SHA-256 recorded at install. A tool name, capability or provider string never qualifies.
    /// </summary>
    public static bool IsCoreProgram(string? executablePath, IEnumerable<Connections.CoreProgram> installed) =>
        Connections.CorePrograms.Verify(executablePath, installed);

    /// <param name="access">Full Access, asked through its enumerated effects.</param>
    /// <param name="buildRunsCommands">A build request that runs commands already hands the provider its workspace mode, with or without Full Access.</param>
    /// <param name="nativeWorkspaceMode">The provider has a sandboxed workspace mode of its own. Declared adapter data, not an id test.</param>
    public static ExecutionAccess For(bool direct, bool executorTask, bool planWritesFiles, bool commandsAllowed, FullAccessPolicy access, bool buildRunsCommands, bool nativeWorkspaceMode)
    {
        var writes = planWritesFiles && !direct;
        var granted = (access.Allows(AccessEffect.NativeWorkspaceMode) || buildRunsCommands) && !direct;
        var commands = commandsAllowed && !direct;
        var autonomy = granted && nativeWorkspaceMode;
        // A build that runs commands, a task that declares commands or the Run commands setting only lets the agent use the shared allowlist.
        // Full Access is the only way to widen it to any command.
        var anyCommand = commands && access.Allows(AccessEffect.ShellCommands);
        return new(writes, commands, autonomy, anyCommand);
    }
}
