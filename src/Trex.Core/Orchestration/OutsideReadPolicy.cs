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
    /// <summary>
    /// The path, or a folder on the way to it, is a link (symbolic link or junction) below the allowed folder, so it may lead anywhere.
    /// Never followed.
    /// </summary>
    Linked,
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
            // Sign-in tokens of the agent CLIs T-Rex drives: Claude Code's .credentials.json (Linux and Windows; macOS keeps it in the Keychain),
            // Gemini CLI's Google sign-in, Codex's home folder (auth.json) and OpenCode's configuration and saved provider keys.
            H(".claude", ".credentials.json"), H(".gemini", "oauth_creds.json"), H(".codex"), H(".config", "opencode"),
            H(".local", "share", "opencode", "auth.json"),
            // T-Rex's own secret store
            Path.Combine(dataRoot, "secure"),
        };
        // The same files where the user moved the CLI's folder (CLAUDE_CONFIG_DIR, CODEX_HOME), as Claude Code and Codex read them.
        foreach (var (variable, file) in new[] { ("CLAUDE_CONFIG_DIR", ".credentials.json"), ("CODEX_HOME", "") })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } moved)
            {
                try { list.Add(Path.GetFullPath(file.Length > 0 ? Path.Combine(moved, file) : moved)); }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
            }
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

    /// <summary>
    /// A protected location or password database, by the path as written and by the path it really leads to: a link (symbolic link or
    /// junction) anywhere on the way is resolved first, so a link into a protected location is protected too.
    /// </summary>
    public static bool IsProtected(string fullPath, string dataRoot) => IsProtectedAsWritten(fullPath, dataRoot) || IsProtectedAsWritten(RealPath(fullPath), dataRoot);

    private static bool IsProtectedAsWritten(string fullPath, string dataRoot) =>
        ProtectedLocations(dataRoot).Any(location => IsInside(location, fullPath))
        || ProtectedExtensions.Contains(Path.GetExtension(fullPath), StringComparer.OrdinalIgnoreCase);

    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    /// <summary>
    /// The path with every link (symbolic link or junction) on the way resolved, component by component. Other reparse points (cloud
    /// placeholders) are not links. A path that cannot be resolved is returned as written; the protected check still applies to it.
    /// </summary>
    public static string RealPath(string fullPath) => RealPath(fullPath, 0);

    private static string RealPath(string fullPath, int depth)
    {
        try
        {
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root) || depth > 32) return fullPath;
            var current = root;
            foreach (var part in fullPath[root.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries))
            {
                var next = Path.Combine(current, part);
                current = LinkInfo(next)?.ResolveLinkTarget(returnFinalTarget: true) is { } target ? RealPath(target.FullName, depth + 1) : next;
            }
            return current.TrimEnd(Separators) is { Length: > 0 } real ? real : fullPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return fullPath; }
    }

    /// <summary>The entry at <paramref name="path"/> when it is a symbolic link or junction (its target may be missing); otherwise null.</summary>
    private static FileSystemInfo? LinkInfo(string path)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        return info.LinkTarget is not null ? info : null;
    }

    /// <summary>
    /// The first entry strictly below <paramref name="folder"/> on the way to <paramref name="fullPath"/> (the path itself included) that is a
    /// link, or null when there is none. An entry that cannot be inspected counts as a link.
    /// </summary>
    public static string? LinkBelow(string folder, string fullPath)
    {
        var top = folder.TrimEnd(Separators);
        for (var current = fullPath.TrimEnd(Separators); current.Length > top.Length && IsInside(top, current); current = Path.GetDirectoryName(current) ?? "")
        {
            try { if (LinkInfo(current) is not null) return current; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return current; }
        }
        return null;
    }

    /// <summary>
    /// The decision for one path. Full Access turns reading outside the project on (still asking per folder); only the separate
    /// whole-computer choice skips the question, and the protected list applies in every mode, to the path as written and to where it leads.
    /// Inside an allowed folder no link below that folder is followed, so the folder boundary holds; whole-computer reading has no folder
    /// boundary, so there only the resolved path's protection decides.
    /// </summary>
    public static OutsideReadDecision Decide(string fullPath, PermissionSettings permissions, bool fullAccess, IEnumerable<string> approvedFolders, string dataRoot)
    {
        if (IsProtected(fullPath, dataRoot)) return OutsideReadDecision.Protected;
        if (!permissions.ReadFiles || !(permissions.ReadOutsideProject || fullAccess)) return OutsideReadDecision.Off;
        if (permissions.ReadWholeComputer) return OutsideReadDecision.Allowed;
        var folders = permissions.OutsideFolders.Concat(approvedFolders).Select(Expand).OfType<string>().Where(folder => IsInside(folder, fullPath)).ToList();
        if (folders.Count > 0)
            return folders.Any(folder => LinkBelow(folder, fullPath) is null) ? OutsideReadDecision.Allowed : OutsideReadDecision.Linked;
        return OutsideReadDecision.Ask;
    }

    /// <summary>The folder to ask about for a path: the path itself when it is a folder, otherwise the folder that holds it.</summary>
    public static string FolderFor(string fullPath) => Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath) ?? fullPath;

    /// <summary>
    /// Copies an allowed path (a file, or the files of a folder up to the limits) into <paramref name="staging"/> and returns the copies.
    /// Protected locations inside the folder are skipped, also when a link leads there. Links inside a folder are not followed. The originals
    /// are never given to agents, so they cannot be changed through this path.
    /// </summary>
    public static IReadOnlyList<(string Original, string Copy)> CopyReadOnly(string fullPath, string staging, string dataRoot, ref long totalBytes) =>
        CopyReadOnly(fullPath, staging, dataRoot, ref totalBytes, out _);

    /// <summary>
    /// <inheritdoc cref="CopyReadOnly(string, string, string, ref long)"/> <paramref name="truncated"/> is true when files were left out
    /// because the file count or the total size limit was reached. The enumeration stops at the file limit and once the size budget is used
    /// up, so a folder with very many files is not walked to the end.
    /// </summary>
    public static IReadOnlyList<(string Original, string Copy)> CopyReadOnly(string fullPath, string staging, string dataRoot, ref long totalBytes, out bool truncated)
    {
        truncated = false;
        var copies = new List<(string, string)>();
        IEnumerable<string> files = File.Exists(fullPath) ? [fullPath]
            : Directory.Exists(fullPath) ? Directory.EnumerateFiles(fullPath, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
            : [];
        var root = File.Exists(fullPath) ? Path.GetDirectoryName(fullPath)! : fullPath;
        // The enumeration skips links, so below the root every file's real path is the root's real path plus the same relative path.
        var realRoot = RealPath(root);
        var target = Path.Combine(staging, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(fullPath.ToLowerInvariant())))[..8] + "-" + Path.GetFileName(fullPath));
        foreach (var file in files)
        {
            if (copies.Count >= MaxFiles || totalBytes >= MaxTotalBytes) { truncated = true; break; }
            var real = File.Exists(fullPath) ? RealPath(file) : Path.Combine(realRoot, Path.GetRelativePath(root, file));
            if (IsProtectedAsWritten(file, dataRoot) || IsProtectedAsWritten(real, dataRoot)) continue;
            var info = new FileInfo(file);
            if (info.Length > MaxFileBytes) continue;
            if (totalBytes + info.Length > MaxTotalBytes) { truncated = true; continue; }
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
