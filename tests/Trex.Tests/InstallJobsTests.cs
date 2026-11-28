using Trex.Core.Connections;
using Trex.Core.Integrations;

namespace Trex.Tests;

/// <summary>Tool installations are visible from the first instant, stream their output, can be cancelled, and leave the right state behind.</summary>
public class InstallJobsTests
{
    private static IntegrationEntry Entry(string id, string file, params string[] arguments) => new()
    {
        Id = id, Name = "Test " + id, Repository = "example/" + id, Category = "Test", Kind = IntegrationKind.CliTool, Description = "d", License = "MIT",
        Concerns = "none", Install = IntegrationInstall.Command, InstallFile = file, InstallArguments = arguments, InstallUrl = "https://example.com",
    };

    [Fact]
    public async Task The_job_exists_the_moment_install_is_called_and_ends_as_failed_with_the_reason()
    {
        using var sandbox = new Sandbox("job-instant");
        var manager = sandbox.Core().Integrations;
        var changes = 0; manager.Jobs.Changed += () => Interlocked.Increment(ref changes);
        var entry = Entry("instant", "dotnet", "--definitely-not-an-option");

        var run = manager.InstallAsync(entry, null, CancellationToken.None);
        // No await yet: the screen can already show Installing, with Cancel.
        Assert.True(manager.Jobs.Get(entry.Id)!.Active);
        Assert.Equal(IntegrationStatus.Installing, manager.View(entry).Status);
        Assert.True(changes >= 1);
        Assert.Equal(1, manager.Jobs.ActiveCount);
        Assert.Contains("already installing", (await manager.InstallAsync(entry, null, CancellationToken.None)).Message);

        var result = await run;
        Assert.False(result.Succeeded);
        var job = manager.Jobs.Get(entry.Id)!;
        Assert.Equal(InstallJobState.Failed, job.State);
        Assert.Contains("failed", job.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(job.Lines());
        Assert.Equal(IntegrationStatus.Failed, manager.View(entry).Status);
        Assert.Equal(0, manager.Jobs.ActiveCount); Assert.Equal(1, manager.Jobs.FailedCount);

        // A second try may start, and dismissing a finished job removes it from the list.
        manager.Jobs.Dismiss(entry.Id);
        Assert.Null(manager.Jobs.Get(entry.Id));
    }

    [Fact]
    public async Task A_successful_install_streams_output_and_the_view_turns_installed_without_a_refresh()
    {
        using var sandbox = new Sandbox("job-success");
        var manager = sandbox.Core().Integrations;
        var entry = Entry("succeeds", "dotnet", "--version");
        var lines = new List<string>();
        var result = await manager.InstallAsync(entry, lines.Add, CancellationToken.None);
        Assert.True(result.Succeeded, result.Message + result.Log);
        var job = manager.Jobs.Get(entry.Id)!;
        Assert.Equal(InstallJobState.Succeeded, job.State);
        Assert.Contains(job.Lines(), line => line.StartsWith("Running: dotnet", StringComparison.Ordinal));
        Assert.True(job.Lines().Count >= 2, "the tool's own output is recorded");
        Assert.Equal(IntegrationStatus.Installed, manager.View(entry).Status);
    }

    [Fact]
    public async Task Cancel_stops_a_running_install_and_the_tool_goes_back_to_available()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sandbox = new Sandbox("job-cancel");
        var manager = sandbox.Core().Integrations;
        var entry = Entry("slow", "ping", "-n", "40", "127.0.0.1");
        var run = manager.InstallAsync(entry, null, CancellationToken.None);
        await Task.Delay(1500);
        Assert.True(manager.Jobs.Get(entry.Id)!.Active);
        Assert.True(manager.CancelInstall(entry.Id));
        var result = await run.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(result.Succeeded);
        Assert.Equal(InstallJobState.Cancelled, manager.Jobs.Get(entry.Id)!.State);
        Assert.Equal(IntegrationStatus.Available, manager.View(entry).Status);
        Assert.False(manager.CancelInstall(entry.Id));
    }

    [Fact]
    public void Piper_is_listed_once_as_a_single_unified_entry()
    {
        using var sandbox = new Sandbox("piper-once");
        var core = sandbox.Core();
        var rows = ToolsCatalog.Build(core, CapabilityHub.Build(core, [], [], null, false, useProfileTeam: false), null);
        var piper = rows.Where(row => row.Name.Contains("Piper", StringComparison.OrdinalIgnoreCase)).ToList();
        var only = Assert.Single(piper);
        Assert.Equal(ToolType.GitHubProject, only.Type);
        Assert.Contains("stars", only.Meta);
        Assert.Null(ProductionTools.FindDefinition("piper"));
    }
}
