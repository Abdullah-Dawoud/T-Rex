using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// Work order item 96: under Full Access the control server was built for every call, and for OpenCode and Antigravity that wrote
/// opencode.json and .agents/mcp_config.json into the project on a chat, question or plan call. A call that only reads now writes nothing
/// into the project: OpenCode's entry lives in T-Rex's own folder, and Antigravity's is written only by a build task.
/// </summary>
public sealed class ControlBridgeReadOnlyCallTests
{
    [Fact]
    public async Task A_read_only_call_leaves_the_project_unchanged_and_reuses_an_entry_a_build_task_wrote()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-control-readonly-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        var data = Path.Combine(root, "data", "control");
        Directory.CreateDirectory(project);
        try
        {
            await using var bridge = new TrexControlBridge([
                new ControlTool("tools_list", "List tools.", new { }, [], (_, _) => Task.FromResult<object?>(new { ok = true })),
            ]);

            Assert.False(ControlBridgeConfig.EnsureAntigravity(project, bridge.Spec, data, write: false));
            Assert.Empty(Directory.EnumerateFileSystemEntries(project));

            // OpenCode's entry is in T-Rex's own folder, so the project stays empty whatever the call is.
            Assert.NotNull(ControlBridgeConfig.OpenCodeConfig(project, bridge.Spec, data));
            Assert.Empty(Directory.EnumerateFileSystemEntries(project));

            Assert.True(ControlBridgeConfig.EnsureAntigravity(project, bridge.Spec, data));
            var before = Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories).ToDictionary(file => file, File.ReadAllText);

            Assert.True(ControlBridgeConfig.EnsureAntigravity(project, bridge.Spec, data, write: false));
            var after = Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories).ToDictionary(file => file, File.ReadAllText);
            Assert.Equal(before, after);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }
}
