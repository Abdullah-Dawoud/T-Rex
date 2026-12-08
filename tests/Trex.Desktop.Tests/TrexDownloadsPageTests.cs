using Trex.Core;
using Trex.Core.Downloads;
using Trex.Core.Platform;
using Trex.Desktop.Pages;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexDownloadsPageTests
{
    [AvaloniaFact]
    public void Downloads_advertised_keyboard_shortcut_opens_its_page()
    {
        var core = NewCore(Path.Combine(Path.GetTempPath(), "trex-download-shortcut-" + Guid.NewGuid().ToString("N")));
        var workspace = new Workspace(core); var window = new MainWindow(workspace);
        try
        {
            window.Show();
            // Read the digit the sidebar prints for this page, so the test states the promise and not a number.
            var digit = MainWindow.NavDigitLabel("downloads");
            Assert.NotNull(digit);
            var advertised = Enum.Parse<Avalonia.Input.Key>("D" + digit);
            var shortcut = Assert.Single(window.KeyBindings, binding => binding.Gesture?.Key == advertised);
            shortcut.Command!.Execute(null); window.UpdateLayout();
            Assert.Contains(window.GetVisualDescendants(), control => AutomationProperties.GetName(control) == "Download manager");
        }
        finally { window.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void External_setup_operation_is_visible_cancellable_and_persisted_after_reopen()
    {
        var home = Path.Combine(Path.GetTempPath(), "trex-downloads-ui-" + Guid.NewGuid().ToString("N"));
        var core = NewCore(home);
        var workspace = new Workspace(core);
        var window = new MainWindow(workspace) { Width = 1100, Height = 800 };
        var operation = core.Downloads.RegisterExternalOperation("fixture-install", "Fixture runtime", "Required runtime setup",
            "Fixture publisher", new Uri("https://example.invalid/runtime"), "Terms not reviewed", Path.Combine(core.Platform.Paths.DataRoot, "fixture-runtime"));
        try
        {
            window.Show(); window.Navigate("downloads"); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "Downloads, 1 active operation");
            var page = window.Page<DownloadsPage>("downloads");
            Assert.Contains(page.View.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Fixture runtime") == true);
            Assert.Contains(page.View.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("size unknown") == true);
            page.View.GetVisualDescendants().OfType<Expander>().Single().IsExpanded = true; window.UpdateLayout();
            Assert.Contains(page.View.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Terms not reviewed") == true);
            operation.ReportVerification("Checking the fixture executable"); page.Refresh(); window.UpdateLayout();
            Assert.Contains(page.View.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Verifying");
            operation.ReportActivation("Registering the fixture integration"); page.Refresh(); window.UpdateLayout();
            Assert.Contains(page.View.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Activating");
            page.View.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Cancel")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(operation.CancellationToken.IsCancellationRequested);
            operation.Cancelled(); page.Refresh(); Dispatcher.UIThread.RunJobs();
            operation.ReportProgress("Late callback from stopped installer");
            Assert.Equal(DownloadState.Cancelled, operation.Snapshot.State);
            Assert.Contains(window.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "Downloads");
            Assert.Contains(page.View.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("Cancelled") == true);
        }
        finally { window.Close(); workspace.Shutdown(); }

        var reopenedCore = NewCore(home);
        var reopenedWorkspace = new Workspace(reopenedCore);
        var reopened = new MainWindow(reopenedWorkspace) { Width = 1100, Height = 800 };
        try
        {
            reopened.Show(); reopened.Navigate("downloads"); reopened.UpdateLayout();
            var snapshot = Assert.Single(reopenedCore.Downloads.GetAll());
            Assert.Equal("Fixture runtime", snapshot.Name);
            Assert.Equal(DownloadState.Cancelled, snapshot.State);
            Assert.Contains(reopened.Page<DownloadsPage>("downloads").View.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text?.Contains("Cancelled") == true);
        }
        finally { reopened.Close(); reopenedWorkspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Explicit_parent_identity_renders_nested_group_and_cancels_every_member()
    {
        var home = Path.Combine(Path.GetTempPath(), "trex-download-group-ui-" + Guid.NewGuid().ToString("N"));
        var core = NewCore(home);
        var workspace = new Workspace(core);
        var window = new MainWindow(workspace) { Width = 1100, Height = 800 };
        var group = new DownloadGroup("skill-import-job", "Example skill", "Resolve and import pinned package", IsOwner: true);
        var owner = core.Downloads.RegisterExternalOperation(group.Id, group.Title, group.Purpose, "GitHub",
            new Uri("https://github.com/example/repo/tree/main/skills/example"), null, "Import cache", group: group);
        var child = core.Downloads.RegisterExternalOperation("skill-file-child", "SKILL.md", "Community skill file", "GitHub",
            new Uri("https://github.com/example/repo/raw/main/SKILL.md"), null, "File cache", group: group with { IsOwner = false });
        try
        {
            window.Show(); window.Navigate("downloads"); window.UpdateLayout();
            var page = window.Page<DownloadsPage>("downloads");
            Assert.Single(page.View.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Example skill");
            var expander = Assert.Single(page.View.GetVisualDescendants().OfType<Expander>());
            expander.IsExpanded = true;
            window.UpdateLayout();
            Assert.Contains(page.View.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("SKILL.md") == true);
            owner.ReportProgress("Package setup is running.");
            child.ReportProgress("Package setup is running.");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var retainedExpander = Assert.Single(page.View.GetVisualDescendants().OfType<Expander>());
            retainedExpander.IsExpanded = true;
            owner.ReportProgress("Package setup is running.");
            page.Refresh();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.Same(retainedExpander, Assert.Single(page.View.GetVisualDescendants().OfType<Expander>()));
            Assert.True(retainedExpander.IsExpanded);
            if (Environment.GetEnvironmentVariable("TREX_PRODUCT_UX_IMAGES") is { Length: > 0 } output)
            {
                Directory.CreateDirectory(output);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                using var image = Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window);
                Assert.NotNull(image);
                image.Save(Path.Combine(output, "downloads-expanded.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            page.View.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Cancel group")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(owner.CancellationToken.IsCancellationRequested);
            Assert.True(child.CancellationToken.IsCancellationRequested);
        }
        finally { window.Close(); workspace.Shutdown(); }
    }

    private static TrexCore NewCore(string home)
    {
        var core = new TrexCore(PlatformFactory.Create(home));
        core.Settings.FirstRunComplete = true; core.Settings.EnabledAgents = []; core.Settings.CheckForUpdates = false;
        return core;
    }
}
