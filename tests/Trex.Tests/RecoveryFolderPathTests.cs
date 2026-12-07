using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>Item 206: the recovery folder that quarantine_file writes into could never be read again.</summary>
public class RecoveryFolderPathTests
{
    [Fact]
    public void The_recovery_folder_resolves_only_for_reading_tools()
    {
        var root = Directory.CreateTempSubdirectory("trex-recovery-").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, ".trex-mcp-recovery")).FullName;
            File.WriteAllText(Path.Combine(folder, "abc-notes.txt"), "x");

            Assert.EndsWith("abc-notes.txt", RequestEngine.ResolveWorkspaceMcpPath(root, ".trex-mcp-recovery/abc-notes.txt", recovery: true));
            Assert.Equal(folder, RequestEngine.ResolveWorkspaceMcpPath(root, ".trex-mcp-recovery", directory: true, recovery: true));

            Assert.Throws<UnauthorizedAccessException>(() => RequestEngine.ResolveWorkspaceMcpPath(root, ".trex-mcp-recovery/abc-notes.txt"));
            Assert.Throws<UnauthorizedAccessException>(() => RequestEngine.ResolveWorkspaceMcpPath(root, ".git/config", recovery: true));
            Assert.Throws<UnauthorizedAccessException>(() => RequestEngine.ResolveWorkspaceMcpPath(root, ".trex-mcp-recovery/.env", recovery: true));
            Assert.Throws<UnauthorizedAccessException>(() => RequestEngine.ResolveWorkspaceMcpPath(root, "src/.trex-mcp-recovery/a", recovery: true));
        }
        finally { Directory.Delete(root, true); }
    }
}
