namespace Trex.Core.Platform;

/// <summary>
/// Files and folders T-Rex creates belong to its user alone. One helper decides that, so a folder is not created with the process umask in one
/// place and 0700 in another: folders get owner-only access (0700 on macOS and Linux, the profile's ACL on Windows) and files get 0600.
/// </summary>
public static class OwnerOnly
{
    public const UnixFileMode FolderMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    public const UnixFileMode FileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Creates the folder and its parents, and makes the folder itself owner-only.</summary>
    public static string Directory(string path)
    {
        System.IO.Directory.CreateDirectory(path);
        Restrict(path);
        return path;
    }

    /// <summary>Makes an existing folder owner-only (0700).</summary>
    public static void Restrict(string folder)
    {
        if (OperatingSystem.IsWindows()) return;
        try { System.IO.File.SetUnixFileMode(folder, FolderMode); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    /// <summary>Writes a text file only its owner can read, then makes sure of the mode.</summary>
    public static void WriteAllText(string path, string text)
    {
        System.IO.File.WriteAllText(path, text);
        RestrictFile(path);
    }

    /// <summary>Writes bytes only their owner can read, then makes sure of the mode.</summary>
    public static void WriteAllBytes(string path, byte[] bytes)
    {
        System.IO.File.WriteAllBytes(path, bytes);
        RestrictFile(path);
    }

    /// <summary>Makes an existing file owner-only (0600).</summary>
    public static void RestrictFile(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try { System.IO.File.SetUnixFileMode(path, FileMode); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    /// <summary>
    /// Every folder the profile keeps data in, created once with the same rule: the data root, the folders inside it, the logs and the cache. A
    /// folder that cannot be created is left to the code that needs it, so a read-only home still starts.
    /// </summary>
    public static void PrepareProfile(AppPaths paths)
    {
        foreach (var folder in new[]
        {
            paths.DataRoot, paths.Projects, paths.Sessions, paths.Skills, paths.Backups, paths.Secrets,
            paths.LogsRoot, paths.CacheRoot, paths.Updates, paths.Temp,
        })
        {
            try { Directory(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
    }
}
