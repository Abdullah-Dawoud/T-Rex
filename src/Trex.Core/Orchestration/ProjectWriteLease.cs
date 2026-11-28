using System.Text;

namespace Trex.Core.Orchestration;

internal static class ProjectWriteLease
{
    internal static FileStream? TryAcquire(string project, string sessionId, out string problem)
    {
        problem = "";
        FileStream? lease = null;
        try
        {
            var directoryPath = Path.Combine(Path.GetFullPath(project), ".trex-runtime");
            Directory.CreateDirectory(directoryPath);
            var path = Path.Combine(directoryPath, "write.lock");
            if (new DirectoryInfo(directoryPath).LinkTarget is not null || new FileInfo(path).LinkTarget is not null)
                throw new IOException("Linked write ownership paths are unsupported.");
            lease = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            lease.SetLength(0);
            lease.Write(Encoding.UTF8.GetBytes($"{Environment.ProcessId} {sessionId}\n"));
            lease.Flush(true);
            // Keep the file. The OS releases its exclusive handle on exit or crash.
            return lease;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            lease?.Dispose();
            problem = "T-Rex could not acquire project write ownership. Another request may be writing this project, or the lock folder is unavailable. Check active work and retry.";
            return null;
        }
    }
}
