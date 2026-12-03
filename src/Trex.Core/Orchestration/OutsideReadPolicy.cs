using Trex.Core.Settings;

namespace Trex.Core.Orchestration;

/// <summary>What T-Rex does with one path outside the project that a request names.</summary>
public enum OutsideReadDecision
{
    /// <summary>Inside a folder the user allowed (or whole-computer reading is on): T-Rex gives agents a read-only copy.</summary>
    Allowed,
    /// <summary>Reading outside the project is on, but this folder is not allowed yet: T-Rex asks the user once.</summary>
    Ask,
    /// <summary>Reading outside the project is off. T-Rex says so and where to turn it on.</summary>
    Off,
    /// <summary>A fixed protected location (keys, credentials, browser profiles, password stores, T-Rex's secret store). Never read.</summary>
    Protected,
}

/// <summary>
/// Reading files outside the project. Reads only: agents get read-only copies made by T-Rex, never the folder itself, so writing outside
/// the project always needs its own approval. A fixed list of protected locations is refused in every mode, including whole-computer mode.
/// </summary>
public static class OutsideReadPolicy
{
    public const string SettingLocation = "Settings > Permissions > Read files outside the project";

    /// <summary>Largest single file and total size T-Rex copies for one request.</summary>
    public const long MaxFileBytes = 20L * 1024 * 1024;
    public const long MaxTotalBytes = 50L * 1024 * 1024;
    public const int MaxFiles = 200;

    private static StringComparison PathComparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>Full paths outside <paramref name="project"/> that the request names (absolute paths and ~/ paths).</summary>
    public static IReadOnlyList<string> PathsIn(string request, string? project) =>
        RequestClassifier.AbsolutePaths(request).Select(Expand).OfType<string>()
            .Where(path => project is null || !IsInside(project, path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static string? Expand(string path)
    {
        try
        {
            if (path.StartsWith("~/", StringComparison.Ordinal)) path = Path.Combine(Home, path[2..]);
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) is { Length: > 0 } full ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static bool IsInside(string folder, string path)
    {
        var root = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return (path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar).StartsWith(root, PathComparison);
    }

    /// <summary>Protected locations, refused in every mode. Paths are compared after full-path normalisation.</summary>
    public static IReadOnlyList<string> ProtectedLocations(string dataRoot)
    {
        var home = Home;
        string H(params string[] parts) => Path.Combine([home, .. parts]);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var list = new List<string>
        {
            // Keys and cloud credentials
            H(".ssh"), H(".aws"), H(".gnupg"), H(".azure"), H(".kube"), H(".docker"), H(".netrc"), H(".git-credentials"), H(".config", "gcloud"),
            // Password stores
            H(".password-store"), H(".local", "share", "keyrings"), H("Library", "Keychains"),
            // Browser profiles (Windows, macOS, Linux)
            H(".mozilla"), H(".config", "google-chrome"), H(".config", "chromium"), H(".config", "BraveSoftware"), H(".config", "microsoft-edge"),
            H("Library", "Application Support", "Google", "Chrome"), H("Library", "Application Support", "Firefox"),
            H("Library", "Application Support", "Microsoft Edge"), H("Library", "Application Support", "BraveSoftware"), H("Library", "Safari"),
            // T-Rex's own secret store
            Path.Combine(dataRoot, "secure"),
        };
        if (local.Length > 0)
            list.AddRange([Path.Combine(local, "Google", "Chrome", "User Data"), Path.Combine(local, "Microsoft", "Edge", "User Data"),
                Path.Combine(local, "BraveSoftware"), Path.Combine(local, "Chromium"), Path.Combine(local, "1Password"), Path.Combine(local, "Microsoft", "Credentials")]);
        if (roaming.Length > 0)
            list.AddRange([Path.Combine(roaming, "Mozilla", "Firefox"), Path.Combine(roaming, "Bitwarden"), Path.Combine(roaming, "KeePass"),
                Path.Combine(roaming, "KeePassXC"), Path.Combine(roaming, "Microsoft", "Credentials"), Path.Combine(roaming, "Microsoft", "Protect")]);
        return list;
    }

    /// <summary>Password database files are protected wherever they are.</summary>
    private static readonly string[] ProtectedExtensions = [".kdbx", ".kdb", ".1pux", ".opvault", ".keychain", ".keychain-db"];

    public static bool IsProtected(string fullPath, string dataRoot) =>
        ProtectedLocations(dataRoot).Any(location => IsInside(location, fullPath))
        || ProtectedExtensions.Contains(Path.GetExtension(fullPath), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The decision for one path. Full Access turns reading outside the project on (still asking per folder); only the separate
    /// whole-computer choice skips the question, and the protected list applies in every mode.
    /// </summary>
    public static OutsideReadDecision Decide(string fullPath, PermissionSettings permissions, bool fullAccess, IEnumerable<string> approvedFolders, string dataRoot)
    {
        if (IsProtected(fullPath, dataRoot)) return OutsideReadDecision.Protected;
        if (!permissions.ReadFiles || !(permissions.ReadOutsideProject || fullAccess)) return OutsideReadDecision.Off;
        if (permissions.ReadWholeComputer) return OutsideReadDecision.Allowed;
        if (permissions.OutsideFolders.Concat(approvedFolders).Select(Expand).OfType<string>().Any(folder => IsInside(folder, fullPath)))
            return OutsideReadDecision.Allowed;
        return OutsideReadDecision.Ask;
    }

    /// <summary>The folder to ask about for a path: the path itself when it is a folder, otherwise the folder that holds it.</summary>
    public static string FolderFor(string fullPath) => Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath) ?? fullPath;

    /// <summary>
    /// Copies an allowed path (a file, or the files of a folder up to the limits) into <paramref name="staging"/> and returns the copies.
    /// Protected locations inside the folder are skipped. The originals are never given to agents, so they cannot be changed through this path.
    /// </summary>
    public static IReadOnlyList<(string Original, string Copy)> CopyReadOnly(string fullPath, string staging, string dataRoot, ref long totalBytes)
    {
        var copies = new List<(string, string)>();
        IEnumerable<string> files = File.Exists(fullPath) ? [fullPath]
            : Directory.Exists(fullPath) ? Directory.EnumerateFiles(fullPath, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
            : [];
        var root = File.Exists(fullPath) ? Path.GetDirectoryName(fullPath)! : fullPath;
        var target = Path.Combine(staging, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fullPath.ToLowerInvariant())))[..8] + "-" + Path.GetFileName(fullPath));
        foreach (var file in files)
        {
            if (copies.Count >= MaxFiles || IsProtected(file, dataRoot)) continue;
            var info = new FileInfo(file);
            if (info.Length > MaxFileBytes || totalBytes + info.Length > MaxTotalBytes) continue;
            var destination = File.Exists(fullPath) ? Path.Combine(target, Path.GetFileName(file)) : Path.Combine(target, Path.GetRelativePath(root, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
            File.SetAttributes(destination, FileAttributes.ReadOnly);
            totalBytes += info.Length;
            copies.Add((file, destination));
        }
        return copies;
    }
}
