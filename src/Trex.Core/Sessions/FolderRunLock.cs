namespace Trex.Core.Sessions;

/// <summary>
/// One agent task per project folder. Two runs in the same folder would edit the same files at the same time, so the second waits.
/// Runs in different folders, and chats without a project (each has its own T-Rex folder), never wait for each other.
/// </summary>
public static class FolderRunLock
{
    /// <summary>The running chat that holds <paramref name="projectPath"/>, or null when the folder is free.</summary>
    public static Session? Holder(IEnumerable<Session> running, string projectPath) =>
        projectPath.Length == 0 ? null : running.FirstOrDefault(session => !session.Projectless && SessionStore.SamePath(session.Project, projectPath));
}
