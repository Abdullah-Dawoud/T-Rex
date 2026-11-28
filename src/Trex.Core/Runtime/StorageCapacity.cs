namespace Trex.Core.Runtime;

/// <summary>Small local reserve for durable request state, independent of provider availability.</summary>
public static class StorageCapacity
{
    public const long MinimumTaskFreeBytes = 256L * 1024 * 1024;
    public static string Check(params string[] paths) => Preflight(paths, AvailableBytes);

    internal static long? AvailableBytes(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static string Preflight(IEnumerable<string> paths, Func<string, long?> probe)
    {
        foreach (var path in paths.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct())
        {
            var available = probe(path);
            if (available is null) return "Storage availability could not be verified. Check the project and history volume before starting another task.";
            if (available < MinimumTaskFreeBytes)
                return $"Low disk space: {available:N0} bytes available; at least {MinimumTaskFreeBytes:N0} bytes are reserved for task history. Free storage before starting another task. No provider was started.";
        }
        return "";
    }
}
