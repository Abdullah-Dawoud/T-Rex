using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Skills;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexCavemanJourneyTests
{
    [AvaloniaFact]
    public async Task Discover_review_cancel_install_enable_select_and_supply_in_isolated_profile()
    {
        var home = Path.Combine(Path.GetTempPath(), "trex-caveman-journey-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home)); core.Settings.FirstRunComplete = true;
        core.Settings.EnabledAgents = ["codex"];
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        try
        {
            var page = main.Page<SkillsPage>("skills");
            page.BrowseAvailable("caveman microsoft");
            var tab = page.View.GetLogicalDescendants().OfType<TabControl>().Single();
            Assert.Equal("Available", Assert.IsType<TabItem>(tab.SelectedItem).Header);
            var content = Assert.IsAssignableFrom<Control>(Assert.IsType<TabItem>(tab.SelectedItem).Content);
            Assert.Contains(content.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "Caveman · General response style (Microsoft HVE)");
            Assert.DoesNotContain(content.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "Caveman Commit Messages");
            Assert.Empty(core.Skills.Installed());

            // Every wait is bounded: a dialog nobody answers must fail this test, never stall the suite.
            static async Task Bounded(Task task) => await task.WaitAsync(TimeSpan.FromSeconds(20));
            bool Showing(string title) => main.Dialogs.IsOpen && main.Dialogs.GetLogicalDescendants().OfType<TextBlock>().Any(text => text.Text == title);
            async Task Answer(string title, int choice)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                while (!Showing(title)) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(20, timeout.Token); }
                main.Dialogs.Close(choice);
            }

            var cancelled = page.InstallByIdAsync("caveman-hve");
            var reviewed = main.Dialogs.GetLogicalDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Reviewed skill instructions");
            Assert.True(reviewed.IsReadOnly);
            Assert.Contains("microsoft/hve-core", reviewed.Text);
            main.Dialogs.Close(1); await Bounded(cancelled);
            Assert.Empty(core.Skills.Installed());

            // The isolated profile has no Cisco Skill Scanner, so installing asks whether to continue unscanned.
            // Declining that question must leave nothing installed.
            var declined = page.InstallByIdAsync("caveman-hve");
            main.Dialogs.Close(0);
            await Answer("Review this skill before it installs?", 1);
            await Answer("Install without a scan?", 1);
            var notices = new List<string>();
            using (var settle = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                while (!declined.IsCompleted)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    if (main.Dialogs.IsOpen)
                    {   // A notice shown after declining is read, then acknowledged.
                        notices.Add(string.Join(" / ", main.Dialogs.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text ?? "")));
                        main.Dialogs.Close(0);
                    }
                    await Task.Delay(20, settle.Token);
                }
            await Bounded(declined);
            Assert.Empty(core.Skills.Installed());
            Assert.Contains(notices, notice => notice.Contains("Installation cancelled during security review."));

            var install = page.InstallByIdAsync("caveman-hve");
            main.Dialogs.Close(0);
            await Answer("Review this skill before it installs?", 1);
            await Answer("Install without a scan?", 0);
            await Bounded(install);
            var installed = Assert.Single(core.Skills.Installed());
            Assert.True(installed.Enabled);
            var off = page.ShowByIdAsync(installed.Id); main.Dialogs.Close(0); await Bounded(off);
            Assert.False(Assert.Single(core.Skills.Installed()).Enabled);
            var on = page.ShowByIdAsync(installed.Id); main.Dialogs.Close(0); await Bounded(on);
            Assert.True(Assert.Single(core.Skills.Installed()).Enabled);

            const string draft = "/caveman full\nExplain this result.";
            var selection = new SkillPicker(main).ShowAsync(draft);
            var check = main.Dialogs.GetLogicalDescendants().OfType<CheckBox>().Single(box => AutomationProperties.GetName(box) == "Use " + installed.Manifest.Name);
            check.IsChecked = false; // The explicit command already suggests it; record a deliberate persistent selection.
            check.IsChecked = true;
            main.Dialogs.Close(0); await Bounded(selection);
            Assert.True(workspace.SkillOverrides[installed.Id]);
            var adapter = new CodexAdapter(new ProcessRunner(core.Platform), core.Platform);
            var supplied = core.Skills.ForProvider(core.Skills.ForRequest(null, [installed.Id]), adapter);
            Assert.Equal(installed.Id, Assert.Single(supplied.Instructions).Id);
            Assert.False(core.Skills.ProviderStatus(installed, adapter, suppliedSkillIds: new HashSet<string> { installed.Id }).UsageObserved);
            Assert.StartsWith(home, installed.Folder, StringComparison.OrdinalIgnoreCase);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
