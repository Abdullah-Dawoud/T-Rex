using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexContextualActivityTests
{
    [AvaloniaFact]
    public void Simple_rows_show_observed_actor_action_and_semantic_outcome()
    {
        using var fixture = new Fixture();
        fixture.Main.Show(); fixture.Main.UpdateLayout();
        var text = fixture.View.GetVisualDescendants().OfType<TextBlock>().Select(item => item.Text).ToArray();
        Assert.Contains("Run source checks", text);
        Assert.Contains(text, value => value?.Contains("Fixture engineer") == true && value.Contains("Completed"));
        Assert.DoesNotContain(text, value => value?.Contains("Exit 0") == true);
        fixture.View.SetDisclosure(ActivityDisclosure.Diagnostic); fixture.Main.UpdateLayout();
        // The disclosure shows the row, not the exit code: the code is in the opened record, for a success as much as a
        // failure, so the test opens the record and reads it there rather than expecting it on the row.
        Assert.DoesNotContain(fixture.View.GetVisualDescendants().OfType<TextBlock>(), item => item.Text?.Contains("Exit 0") == true);
        fixture.View.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Inspect Run source checks").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        fixture.Main.UpdateLayout();
        Assert.Contains(fixture.View.GetVisualDescendants().OfType<TextBlock>(), item => item.Text?.Contains("Exit 0") == true);
    }

    [AvaloniaFact]
    public void Inspector_dismissal_and_utility_switch_hold_until_explicit_selection()
    {
        using var fixture = new Fixture();
        fixture.Main.Show(); fixture.Main.UpdateLayout();
        fixture.Workspace.SelectRuntimeEvent(fixture.Event.Id); fixture.Main.UpdateLayout();
        // Every Kit.Text label is selectable now, so judge the inspector by its evidence text rather than by any selectable block.
        Assert.Contains(fixture.View.GetVisualDescendants().OfType<SelectableTextBlock>(), block => (block.Text ?? "").Contains("Recorded command evidence"));
        var dismiss = Assert.Single(fixture.View.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close selected evidence");
        dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); fixture.Main.UpdateLayout();
        Assert.DoesNotContain(fixture.View.GetVisualDescendants().OfType<SelectableTextBlock>(), block => (block.Text ?? "").Contains("Recorded command evidence"));
        RuntimeEvents.Append(fixture.Session, new() { Kind = RuntimeEventKind.ToolStarted, Agent = "Other engineer", Title = "Inspect source" });
        fixture.View.Refresh(); fixture.Main.UpdateLayout();
        Assert.DoesNotContain(fixture.View.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close selected evidence");
        fixture.Workspace.SelectRuntimeEvent(fixture.Event.Id); fixture.Main.UpdateLayout();
        Assert.Contains(fixture.View.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close selected evidence");
        fixture.View.SetDisclosure(ActivityDisclosure.Detailed); fixture.Main.UpdateLayout();
        fixture.View.SetDisclosure(ActivityDisclosure.Simple); fixture.Main.UpdateLayout();
        Assert.Contains(fixture.View.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close selected evidence");
        fixture.View.SetTab("Tools"); fixture.View.SetTab("Activity"); fixture.Main.UpdateLayout();
        Assert.DoesNotContain(fixture.View.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close selected evidence");
        fixture.Workspace.SelectRuntimeEvent(fixture.Event.Id); fixture.Main.UpdateLayout();
        fixture.Workspace.SelectRuntimeEvent(""); fixture.Main.UpdateLayout();
        Assert.DoesNotContain(fixture.View.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close selected evidence");
        fixture.Workspace.SelectRuntimeEvent(fixture.Event.Id); fixture.Main.UpdateLayout();
        fixture.Workspace.ShowSession(new Session { Id = "different-session", Title = "New task", Projectless = true });
        fixture.Main.UpdateLayout();
        Assert.DoesNotContain(fixture.View.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Close selected evidence");
    }

    private sealed class Fixture : IDisposable
    {
        public Workspace Workspace { get; }
        public MainWindow Main { get; }
        public RuntimeActivityView View { get; }
        public Session Session { get; } = new() { Title = "Observed checks", Projectless = true, Status = SessionStatus.Complete };
        public RuntimeEvent Event { get; }
        public Fixture()
        {
            var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-contextual-" + Guid.NewGuid().ToString("N"))));
            core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
            Workspace = new Workspace(core, null); Main = new MainWindow(Workspace);
            Event = RuntimeEvents.Append(Session, new() { Kind = RuntimeEventKind.CommandCompleted, Agent = "Fixture engineer", Title = "Run source checks", Detail = "Recorded command evidence", ExitCode = 0, NativeId = "fixture-command" });
            Workspace.ShowSession(Session);
            View = new RuntimeActivityView(Main, showNavigation: false); Main.Content = View;
        }
        public void Dispose() { Main.Close(); Workspace.Shutdown(); }
    }
}
