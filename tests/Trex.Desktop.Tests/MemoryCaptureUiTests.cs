using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class MemoryCaptureUiTests
{
    [AvaloniaFact]
    public async Task User_assisted_capture_reviews_and_saves_unverified_snapshot_without_AI()
    {
        var root = Path.Combine(Path.GetTempPath(), "capture-journey-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "Alpha"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home"))); core.Settings.FirstRunComplete = true;
        var destination = core.Memory.Project(project); var grant = MemoryGrant.User(destination.Id);
        var workspace = new Workspace(core, project); var main = new MainWindow(workspace);
        try
        {
            var flow = new MemoryCaptureFlow(main, destination).RunAsync();
            Assert.Equal(3, main.Dialogs.GetLogicalDescendants().OfType<ComboBox>().Single().Items.Count);
            main.Dialogs.GetLogicalDescendants().OfType<ComboBox>().Single().SelectedIndex = 2;
            main.Dialogs.Close(0); // Prepare the user-assisted context.
            main.Dialogs.Close(1); // Continue to paste, without clipboard access.
            main.Dialogs.GetLogicalDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Snapshot JSON").Text = """{"schemaVersion":1,"projectReference":"Alpha","goals":[],"completed":[],"decisions":["Prefer local storage; source still needs review"],"files":[],"bugs":[],"tasks":[],"constraints":[],"preferences":[],"status":"Unverified"}""";
            main.Dialogs.Close(0);
            await WaitForDialog();
            Assert.Empty(core.Memory.Search(grant, "storage"));
            Assert.Contains(main.Dialogs.GetLogicalDescendants().OfType<TextBlock>(), block => block.Text == "Agent-provided project summary · unverified");
            main.Dialogs.Close(0);
            await WaitForDialog();
            var record = Assert.Single(core.Memory.Search(grant, "storage")).Record;
            Assert.Equal("snapshot", record.Source.Type); Assert.Equal(MemoryStatus.NeedsVerification, record.Status);
            Assert.Empty(core.Memory.Search(grant with { ReadImports = false }, "storage"));
            main.Dialogs.Close(0); await flow;

            async Task WaitForDialog()
            {
                for (var i = 0; i < 200 && !main.Dialogs.IsOpen && !flow.IsCompleted; i++) await Task.Delay(10);
                Assert.False(flow.IsFaulted, flow.Exception?.ToString()); Assert.True(main.Dialogs.IsOpen);
            }
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
