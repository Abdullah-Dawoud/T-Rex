using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// What T-Rex creates belongs to its user alone: every profile folder is 0700 and every file it writes is 0600, decided in one helper instead of
/// whatever the process umask happened to be. The cloud notice is built in one place too, so the terminal and the window name the same services.
/// </summary>
public sealed class ProfilePermissionTests
{
    [Fact]
    public void Every_profile_folder_is_owner_only_and_a_written_file_is_owner_only()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sandbox = new Sandbox("profile-modes");
        var paths = PlatformFactory.ResolvePaths(sandbox.Home);
        OwnerOnly.PrepareProfile(paths);

        foreach (var folder in new[] { paths.DataRoot, paths.Projects, paths.Sessions, paths.Skills, paths.Backups, paths.Secrets, paths.LogsRoot, paths.CacheRoot, paths.Updates, paths.Temp })
        {
            Assert.True(Directory.Exists(folder), folder);
            Assert.Equal(OwnerOnly.FolderMode, File.GetUnixFileMode(folder));
        }

        var core = sandbox.Core();
        core.SaveSettings(core.Settings);
        Assert.Equal(OwnerOnly.FileMode, File.GetUnixFileMode(paths.Settings));
    }

    [Fact]
    public async Task A_copy_T_Rex_makes_of_an_attached_file_is_owner_only()
    {
        if (OperatingSystem.IsWindows()) return;
        using var sandbox = new Sandbox("attachment-mode");
        var source = Path.Combine(sandbox.Root, "notes.txt");
        File.WriteAllText(source, "hello");
        var (prepared, refused) = await sandbox.Core().Attachments.PrepareAsync(Path.Combine(sandbox.Root, "attachments"), [source], false, CancellationToken.None);

        Assert.Empty(refused);
        var copy = Assert.Single(prepared).Path;
        Assert.Equal(OwnerOnly.FileMode, File.GetUnixFileMode(copy));
    }

    [Fact]
    public void A_third_party_server_is_trusted_for_no_tool_name_until_one_is_reviewed()
    {
        // Graphify ships its own tool names, so the trusted list names the reviewed ones instead of trusting the package: the ten reads
        // graphifyy 0.9.106 serves are covered and a name it does not serve still needs its own approval.
        var spec = new McpServerSpec("Graphify", "graphify-mcp", [], new Dictionary<string, string>());
        var trusted = new TrustedMcpServer(spec, GraphifyExtension.ReadOnlyTools);
        foreach (var tool in new[] { "query_graph", "get_node", "get_neighbors", "get_community", "god_nodes", "graph_stats", "shortest_path", "list_prs", "get_pr_impact", "triage_prs" })
            Assert.True(trusted.Covers(spec, tool), tool);
        foreach (var tool in new[] { "write_graph", "delete_node", "search_graph", "anything" })
            Assert.False(trusted.Covers(spec, tool), tool);
        Assert.Equal(10, GraphifyExtension.ReadOnlyTools.Count);

        // A reviewed name is the only one that skips the question, and a null list (the old behaviour) covers everything.
        var reviewed = new TrustedMcpServer(spec, new HashSet<string>(StringComparer.Ordinal) { "search_graph" });
        Assert.True(reviewed.Covers(spec, "search_graph"));
        Assert.False(reviewed.Covers(spec, "delete_graph"));
        Assert.True(new TrustedMcpServer(spec, null).Covers(spec, "delete_graph"));
    }

    [Fact]
    public void The_cloud_notice_names_the_hosted_search_provider_when_the_request_can_use_it()
    {
        Assert.Contains(ResearchCapability.Destination, Trex.Core.TrexCore.CloudDestinations([], hostedResearch: true));
        Assert.DoesNotContain(ResearchCapability.Destination, Trex.Core.TrexCore.CloudDestinations([], hostedResearch: false));
    }

    [Fact]
    public void The_hosted_provider_is_in_the_notice_exactly_when_its_server_is_added()
    {
        var web = RequestClassifier.Classify("search the web for the current price", ChatMode.Auto);
        var chat = RequestClassifier.Classify("say hello", ChatMode.Ask);
        var on = new PermissionSettings { Network = true, McpTools = true };
        var off = new PermissionSettings { Network = false, McpTools = true };

        Assert.True(ResearchCapability.WouldAdd(web, on));
        Assert.Single(ResearchCapability.AddDefault(web, on, []), server => server.Name == "trex_web");
        Assert.Contains(ResearchCapability.Destination, Trex.Core.TrexCore.CloudDestinations([], web, on));

        Assert.False(ResearchCapability.WouldAdd(web, off));
        Assert.Empty(ResearchCapability.AddDefault(web, off, []));
        Assert.DoesNotContain(ResearchCapability.Destination, Trex.Core.TrexCore.CloudDestinations([], web, off));

        Assert.False(ResearchCapability.WouldAdd(chat, on));
        Assert.DoesNotContain(ResearchCapability.Destination, Trex.Core.TrexCore.CloudDestinations([], chat, on));
    }
}
