using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Orchestration;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// "Local only" says nothing is sent to cloud services. Filtering the agents was not enough: the request kept its network permission, so the hosted
/// search server T-Rex adds by default could still be added for it.
/// </summary>
public sealed class LocalOnlyRoutingTests
{
    private static PermissionSettings Everything() => new()
    {
        ReadFiles = true, WriteProject = true, ReadOutsideProject = true, ReadWholeComputer = true,
        RunCommands = true, McpTools = true, Network = true, Browser = true, ComputerControl = true,
        ExternalCommunication = true, DestructiveActions = true,
    };

    [Fact]
    public void Local_only_turns_off_every_way_out_and_keeps_the_other_switches()
    {
        var narrowed = LocalOnlyPolicy.Narrow(Everything());
        Assert.False(narrowed.Network);
        Assert.False(narrowed.Browser);
        Assert.False(narrowed.ComputerControl);
        Assert.False(narrowed.ExternalCommunication);
        // A shell command can send any file anywhere, so the mode that promises nothing leaves keeps the shell off too.
        Assert.False(narrowed.RunCommands);
        Assert.False(narrowed.ReadWholeComputer);
        Assert.True(narrowed.ReadFiles);
        Assert.True(narrowed.WriteProject);
        Assert.True(narrowed.McpTools);
        Assert.True(narrowed.DestructiveActions);
    }

    [Fact]
    public void The_local_only_promise_is_backed_by_the_policy_and_names_what_it_keeps_off()
    {
        var narrowed = LocalOnlyPolicy.Narrow(Everything());
        // Every switch that can move data off this computer is off, which is what the promise says.
        Assert.All(new[] { narrowed.Network, narrowed.Browser, narrowed.ComputerControl, narrowed.ExternalCommunication, narrowed.RunCommands },
            Assert.False);
        Assert.Contains("nothing leaves this computer", LocalOnlyPolicy.Promise);
        Assert.Contains("Commands and whole-computer reads stay off", LocalOnlyPolicy.LockNote);
        // The team card shows the promise from this one source, so the words on screen cannot drift from what the policy does.
        var page = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Trex.Desktop", "Pages", "TeamsPage.cs"));
        Assert.Contains("LocalOnlyPolicy.Promise", page);
        Assert.DoesNotContain("Local only: nothing leaves this computer", page);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    [Fact]
    public void Local_only_removes_remote_tool_servers_and_keeps_local_ones()
    {
        var servers = new List<McpServerSpec>
        {
            new("local", "/usr/bin/local-mcp", [], new Dictionary<string, string>()),
            new("hosted", "", [], new Dictionary<string, string>(), "https://mcp.example.com/mcp"),
        };
        var kept = LocalOnlyPolicy.LocalServers(servers);
        Assert.Single(kept);
        Assert.Equal("local", kept[0].Name);
    }

    [Fact]
    public void No_hosted_search_server_is_added_under_local_only()
    {
        var intent = RequestClassifier.Classify("open https://example.com and summarise it");
        Assert.True(intent.Has(NeededCapability.ExternalNetwork));
        // The user allows network and tool servers; Local only narrows that, and the server T-Rex would otherwise add is not added.
        Assert.NotEmpty(ResearchCapability.AddDefault(intent, Everything(), []));
        Assert.Empty(ResearchCapability.AddDefault(intent, LocalOnlyPolicy.Narrow(Everything()), []));
    }
}
