using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Work order item 16: with "Read files" off, native agents are not started in the project. They start in an empty folder outside it, may
/// not change the project, are told the project's files are not available, and the run says so. With "Read files" on nothing changes.
/// </summary>
public sealed class ReadFilesSwitchTests
{
    private const string Done = """{"goal_status":"COMPLETE","reason":"Done.","verification":"checked","tasks":[]}""";

    private static async Task<(AgentInvocation Call, Session Session)> RunAsync(Sandbox box, bool readFiles)
    {
        var lead = FixtureAdapter.Member(box.Platform, "lead", canWrite: true, run: _ => new() { Outcome = RunOutcome.Ok, Text = Done });
        var engine = new RequestEngine(new()
        {
            Project = box.Project, StorageRoot = box.Platform.Paths.DataRoot, Request = "Summarise notes.txt.", Leader = lead, Members = [lead],
            Intent = new(RequestKind.Build, NeededCapability.EditProject, "Fixture"), AskBeforeWrites = false,
            Permissions = new PermissionSettings { ReadFiles = readFiles },
        }, new AgentRegistry(box.Platform, [lead.Adapter]), new ScriptedHost(), new SessionStore(box.Platform.Paths.Sessions));
        var session = await engine.RunAsync(default);
        return (((FixtureAdapter)lead.Adapter).Invocations[0], session);
    }

    [Fact]
    public async Task With_read_files_off_the_agent_starts_outside_the_project_may_not_change_it_and_the_run_says_so()
    {
        using var box = new Sandbox("read-files-off");
        File.WriteAllText(Path.Combine(box.Project, "notes.txt"), "project content");
        var (call, session) = await RunAsync(box, readFiles: false);
        Assert.False(OutsideReadPolicy.IsInside(box.Project, call.WorkingDirectory));
        Assert.Empty(Directory.EnumerateFileSystemEntries(call.WorkingDirectory));
        Assert.True(call.WritesSwitchedOff);
        Assert.Contains("PROJECT FILES: not available", call.Prompt);
        Assert.DoesNotContain("project content", call.Prompt);
        Assert.Contains(session.Timeline, entry => entry.Text.Contains("Read files is off", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_read_files_on_the_agent_starts_in_the_project_as_before()
    {
        using var box = new Sandbox("read-files-on");
        var (call, session) = await RunAsync(box, readFiles: true);
        Assert.Equal(box.Project, call.WorkingDirectory);
        Assert.False(call.WritesSwitchedOff);
        Assert.DoesNotContain(session.Timeline, entry => entry.Text.Contains("Read files is off", StringComparison.Ordinal));
    }

    [Fact]
    public void A_member_whose_project_reads_are_off_cannot_read_files()
    {
        using var box = new Sandbox("read-files-member");
        var member = FixtureAdapter.Member(box.Platform, "lead", canWrite: true);
        Assert.True(member.CanReadFiles);
        Assert.False((member with { ProjectReadsAllowed = false }).CanReadFiles);
    }
}
