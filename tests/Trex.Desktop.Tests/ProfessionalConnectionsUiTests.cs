using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Skills;
using Trex.Core.Teams;
using Trex.Desktop.Pages;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class ProfessionalConnectionsUiTests
{
    [AvaloniaFact]
    public async Task Team_connection_review_can_cancel_then_run_real_local_handshake_without_AI()
    {
        var root = Path.Combine(Path.GetTempPath(), "team-check-ui-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root)); core.Settings.FirstRunComplete = true;
        var binary = FakeAgentLocator.Find();
        Assert.True(File.Exists(binary), binary);
        var skill = core.Skills.AddMcpServer("Synthetic local handshake", binary, ["mcp-server"], new Dictionary<string, string>(), "test-team-handshake");
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var team = JobTeamCatalog.All[0] with { Requirements = [new(RequirementKind.Skill, skill.Id, skill.Manifest.Name, RequirementLevel.Optional, "Synthetic handshake only")] };
        workspace.Settings.TeamSkills[team.Id] = [skill.Id];
        try
        {
            var page = main.Page<TeamsPage>("teams");
            var cancelled = page.CheckConnectionsAsync(team);
            Assert.True(main.Dialogs.IsOpen); main.Dialogs.Close(1); await cancelled;
            Assert.Null(core.ConnectionChecks.GetHandshake(skill.Id));
            var run = page.CheckConnectionsAsync(team); main.Dialogs.Close(0);
            for (var i = 0; i < 1000 && !run.IsCompleted && !main.Dialogs.GetLogicalDescendants().OfType<TextBlock>().Any(block => block.Text == "Team connection results"); i++) await Task.Delay(10);
            Assert.False(run.IsFaulted, run.Exception?.ToString());
            Assert.True(core.ConnectionChecks.GetHandshake(skill.Id)?.Ok);
            Assert.Null(core.ConnectionChecks.Get(skill.Id));
            main.Dialogs.Close(0); await run;
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
