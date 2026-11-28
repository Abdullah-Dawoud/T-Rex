namespace Trex.Core.Sessions;

/// <summary>Private writable folder for a conversation without a user project.</summary>
public static class ConversationWorkspace
{
    public static bool IsOwned(string dataRoot, string path)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        var root = Path.GetFullPath(Path.Combine(dataRoot, "workspaces"));
        var folder = Path.GetFullPath(path);
        return Path.GetDirectoryName(folder)?.Equals(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) == true
            && Guid.TryParseExact(Path.GetFileName(folder), "N", out _)
            && Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0
            && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0;
    }

    public static string GetOrCreate(string dataRoot, Session? continueFrom = null)
    {
        var root = Path.GetFullPath(Path.Combine(dataRoot, "workspaces"));
        var path = Path.Combine(root, Guid.NewGuid().ToString("N"));
        if (continueFrom is { Projectless: true, Project.Length: > 0 } && IsOwned(dataRoot, continueFrom.Project))
            path = Path.GetFullPath(continueFrom.Project);
        Directory.CreateDirectory(path);
        return path;
    }
}
