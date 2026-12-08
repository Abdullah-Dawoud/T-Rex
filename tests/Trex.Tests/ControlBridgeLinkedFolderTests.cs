using Trex.Core.Agents;
using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// Work order item 37: Merge refused a link at mcp_config.json itself but not a linked .agents folder, so enabling the control integration
/// in a project whose .agents was a link created or replaced the file outside the project. Every folder on the way is now checked.
/// </summary>
public sealed class ControlBridgeLinkedFolderTests
{
    private static McpServerSpec Spec() => new("trex_control", "C:/T-Rex/T-Rex.exe", ["--trex-control-relay"],
        new Dictionary<string, string> { ["TREX_CONTROL_PIPE"] = "tc-" + Guid.NewGuid().ToString("N"), ["TREX_CONTROL_TOKEN"] = new string('A', 64) });

    [Fact]
    public void A_project_whose_agents_folder_is_a_link_refuses_the_write_with_a_clear_message()
    {
        var root = Directory.CreateTempSubdirectory("trex-agents-link-").FullName;
        try
        {
            var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
            var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
            OutsideReadLinkTests.LinkDirectory(Path.Combine(project, ".agents"), outside);
            var reasons = new List<string>();

            Assert.False(ControlBridgeConfig.EnsureAntigravity(project, Spec(), Path.Combine(root, "data"), reasons.Add));
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
            Assert.False(Directory.Exists(Path.Combine(root, "data")));
            var reason = Assert.Single(reasons);
            Assert.Contains(".agents folder is a link", reason, StringComparison.Ordinal);
            Assert.DoesNotContain(root, reason, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            var link = Path.Combine(root, "project", ".agents");
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void A_normal_project_writes_normally()
    {
        var root = Directory.CreateTempSubdirectory("trex-agents-plain-").FullName;
        try
        {
            var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
            var reasons = new List<string>();
            Assert.True(ControlBridgeConfig.EnsureAntigravity(project, Spec(), Path.Combine(root, "data"), reasons.Add));
            Assert.True(File.Exists(Path.Combine(project, ".agents", "mcp_config.json")));
            // OpenCode's entry lives in T-Rex's own folder, so the project gets no file from it at all.
            var config = ControlBridgeConfig.OpenCodeConfig(project, Spec(), Path.Combine(root, "data"));
            Assert.NotNull(config);
            Assert.True(File.Exists(config));
            Assert.False(File.Exists(Path.Combine(project, "opencode.json")));
            Assert.Empty(reasons);
        }
        finally { Directory.Delete(root, true); }
    }
}
