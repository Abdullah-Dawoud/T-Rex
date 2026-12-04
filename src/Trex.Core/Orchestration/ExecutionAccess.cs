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
    /// Rule: Full Access is per request, never per role or request kind. Chat, question, plan, planner, executor, reviewer and tester calls all
    /// receive the same shell and file rights; a call that is blocked on its first command blocks every task after it.
    /// </summary>
    /// <summary>
    /// The only exemption from host approvals: the exact executable T-Rex installed for a core program (Skill Security Scanner, Graphify),
    /// with the SHA-256 recorded at install. A tool name, capability or provider string never qualifies.
    /// </summary>
    public static bool IsCoreProgram(string? executablePath, IEnumerable<Connections.CoreProgram> installed) =>
        Connections.CorePrograms.Verify(executablePath, installed);

    /// <param name="planWritesFiles">The plan gives this call files to change.</param>
    /// <param name="projectWritable">The project may be written at all (project grant, Write project setting, workspace not read-only).</param>
    /// <param name="access">Full Access, asked through its enumerated effects.</param>
    /// <param name="buildRunsCommands">A build request that runs commands already hands the provider its workspace mode, with or without Full Access.</param>
    /// <param name="nativeWorkspaceMode">The provider has a workspace mode of its own. Declared adapter data, not an id test.</param>
    public static ExecutionAccess For(bool planWritesFiles, bool projectWritable, bool commandsAllowed, FullAccessPolicy access, bool buildRunsCommands, bool nativeWorkspaceMode)
    {
        // Chat, questions, planning and review are not narrower than a build: under Full Access every call gets the same files and shell.
        var writes = projectWritable && (planWritesFiles || access.Allows(AccessEffect.SameToolsEveryCall));
        var granted = access.Allows(AccessEffect.NativeWorkspaceMode) || buildRunsCommands;
        var commands = commandsAllowed;
        var autonomy = granted && nativeWorkspaceMode;
        // Without Full Access the shared allowlist (and the commands the user approved) applies; Full Access widens it to any command.
        var anyCommand = commands && access.Allows(AccessEffect.ShellCommands);
        return new(writes, commands, autonomy, anyCommand);
    }
}
