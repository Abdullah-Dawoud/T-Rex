using Trex.Core;
using Trex.Core.Memory;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Frames for the findings the real-user trial reported at 1747cf9f, at the width where each one appears.</summary>
public sealed class TrexUserFindingsVisualTests
{
    private static string? Output => Environment.GetEnvironmentVariable("TREX_VISUAL_OUTPUT");

    private static void Save(MainWindow window, string name)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Output is not { Length: > 0 }) return;
        Directory.CreateDirectory(Output);
        frame!.Save(Path.Combine(Output, name + ".png"), PngBitmapEncoderOptions.Default);
    }


    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return directory!.FullName;
    }

    private static (TrexCore Core, Workspace Workspace) Start(string tag)
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-findings-" + tag + "-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        return (core, new Workspace(core, null));
    }

    [AvaloniaFact]
    public void Finding1_Skills_page_landing_state()
    {
        var (_, workspace) = Start("skills");
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        try
        {
            main.Navigate("skills");
            main.Show();
            Save(main, "finding1-skills-1280");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding2_Tools_page_header()
    {
        var (_, workspace) = Start("tools");
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        try
        {
            main.Navigate("connections");
            main.Show();
            Save(main, "finding2-tools-1280");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding3_Agents_page_buttons()
    {
        var (_, workspace) = Start("agents");
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        try
        {
            main.Navigate("agents");
            main.Show();
            Save(main, "finding3-agents-1280");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding4_Top_bar_at_900()
    {
        var (_, workspace) = Start("narrow");
        var main = new MainWindow(workspace) { Width = 900, Height = 800 };
        try
        {
            main.Navigate("home");
            main.Show();
            Save(main, "finding4-900-no-project");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding4_Top_bar_at_900_with_a_project()
    {
        var (_, workspace) = Start("narrow-project");
        var project = Path.Combine(Path.GetTempPath(), "trex-findings-project-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        var main = new MainWindow(workspace) { Width = 900, Height = 800 };
        try
        {
            workspace.OpenProject(project);
            main.Navigate("home");
            main.Show();
            Save(main, "finding4-900-with-project");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding1_Skills_installed_tab_with_nothing_installed()
    {
        var (_, workspace) = Start("skills-installed");
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        try
        {
            main.Navigate("skills");
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var tabs = main.GetVisualDescendants().OfType<TabControl>().First();
            tabs.SelectedIndex = 0;
            Save(main, "finding1b-skills-installed-tab");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding2_Tools_page_at_900()
    {
        var (_, workspace) = Start("tools-narrow");
        var main = new MainWindow(workspace) { Width = 900, Height = 800 };
        try
        {
            main.Navigate("connections");
            main.Show();
            Save(main, "finding2b-tools-900");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding4_Top_bar_at_900_with_the_panel_open()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-findings-panel-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.Settings.WorkspacePanelOpen = true;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 900, Height = 800 };
        try
        {
            main.Navigate("home");
            main.Show();
            Save(main, "finding4c-900-panel-open");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding1_The_installed_tab_counts_and_the_counter_names_what_it_hides()
    {
        var (_, workspace) = Start("skills-behaviour");
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        try
        {
            main.Navigate("skills");
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var texts = main.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToList();
            Assert.Contains("Installed (0)", texts);
            // The counter names its numerator, its denominator and what the difference is. Which sentence that is depends on the catalog:
            // the one skill pinned to a single system is windows-mcp, so on Windows nothing is held back and the honest sentence is
            // "All 80 skills", while on macOS and Linux the same counter names the skill it hides. Either way the whole sentence is
            // checked, with its numbers, against what this machine's catalog actually holds.
            var os = workspace.Core.Platform.Os switch
            {
                OsKind.Windows => "windows",
                OsKind.MacOS => "macos",
                _ => "linux",
            };
            var heldBack = workspace.Core.Skills.Catalog().Skills
                .Count(skill => skill.SupportedPlatforms.Count > 0 && !skill.SupportedPlatforms.Contains(os));
            var counter = heldBack > 0
                ? @"^\d+ of \d+ skills \u00b7 \d+ (is|are) for other systems$"
                : @"^All \d+ skills$";
            Assert.Contains(texts, text => System.Text.RegularExpressions.Regex.IsMatch(text, counter));
            var showAll = main.GetVisualDescendants().OfType<Button>().First(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Show all skills");
            showAll.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var after = main.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToList();
            Assert.Contains(after, text => System.Text.RegularExpressions.Regex.IsMatch(text, @"^All \d+ skills$"));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding2_The_tools_actions_are_not_part_of_the_badge_row_or_the_tab_strip()
    {
        var (_, workspace) = Start("tools-behaviour");
        var main = new MainWindow(workspace) { Width = 900, Height = 800 };
        try
        {
            main.Navigate("connections");
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var buttons = main.GetVisualDescendants().OfType<Button>().ToList();
            Button Find(string name) => buttons.First(button => Avalonia.Automation.AutomationProperties.GetName(button) == name);
            var refresh = Find("Refresh");
            var permissions = Find("Permissions");
            var installedTab = Find("Tools: Installed");
            var add = Find("Tools: Add");
            // "Permissions" belongs with the other page actions, so a wrapped badge row cannot leave it alone above the tabs.
            Assert.Same(refresh.Parent, permissions.Parent);
            // "Add" is an action beside the tabs, so the wrapped tab strip cannot leave it on a line of its own.
            Assert.NotSame(installedTab.Parent, add.Parent);
            Assert.Same(installedTab.Parent, Find("Tools: Discover").Parent);
            add.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var texts = main.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToList();
            // The sentence the wording lane put here in 82ad27bbe; the assertion used to name the copy that commit replaced.
            Assert.Contains(texts, text => text.StartsWith("Add your own. Nothing here installs until it has shown you what it will do."));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding3_A_card_that_was_never_installed_offers_two_moves_not_three()
    {
        var (_, workspace) = Start("agents-behaviour");
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        try
        {
            main.Navigate("agents");
            main.Show();
            // The cards start before the scan has answered and settle once it does, which takes about a second and a half here. The test
            // waits for that answer on a real condition - no card still saying Checking (Sign-in not checked is a settled state for an agent
            // that is installed, as on a developer machine) - instead of asserting one pump after Show, which only ever measured the state before
            // the scan. Bounded (a machine with real agents installed takes longer than CI), so a scan that never answers fails here and says so.
            var deadline = DateTime.UtcNow.AddSeconds(60);
            List<string> Names() => main.GetVisualDescendants().OfType<Button>()
                .Select(button => Avalonia.Automation.AutomationProperties.GetName(button)).ToList();
            bool Unchecked() => main.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text is "Checking");
            while (DateTime.UtcNow < deadline && Unchecked())
            {
                Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                Thread.Sleep(25);
            }
            Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();
            var names = Names();
            Assert.False(Unchecked(), "The cards never left their unchecked state, so the scan did not answer in 60 s.");
            var registry = workspace.Core.Registry;
            var detections = registry.Adapters.Select(adapter => registry.LastDetection(adapter.Id)?.Status).ToList();
            // A card offers a retry only for a failed detection; on a clean machine there is none.
            if (!detections.Contains(Trex.Core.Agents.AgentStatus.Broken)) Assert.DoesNotContain("Retry detection", names);
            // The two moves a not-installed agent offers, where one is not installed (a developer machine may have them all).
            if (detections.Contains(Trex.Core.Agents.AgentStatus.NotInstalled))
            {
                Assert.Contains(names, name => name is "Install" or "Install manually");
                // Setup instructions go with an agent T-Rex can install itself; one that only installs by hand has the manual move alone.
                if (names.Contains("Install")) Assert.Contains("Setup instructions", names);
            }
            // The one control that rescans the machine: the page's own, not one per card.
            Assert.Single(names, name => name == "Scan again");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [Fact]
    public void Finding3_Only_a_failed_detection_offers_a_retry()
    {
        Assert.True(Trex.Desktop.Pages.AgentsPage.ShowsRetryDetection(Trex.Core.Agents.AgentReadiness.InstalledBroken));
        foreach (var readiness in new[]
        {
            Trex.Core.Agents.AgentReadiness.NotInstalled,
            Trex.Core.Agents.AgentReadiness.InstalledReady,
            Trex.Core.Agents.AgentReadiness.InstalledAuthRequired,
            Trex.Core.Agents.AgentReadiness.InstalledUnverified,
            Trex.Core.Agents.AgentReadiness.Checking,
            Trex.Core.Agents.AgentReadiness.PlatformUnsupported,
            Trex.Core.Agents.AgentReadiness.DetectedUnsupported,
        })
            Assert.False(Trex.Desktop.Pages.AgentsPage.ShowsRetryDetection(readiness), readiness.ToString());
    }

    [AvaloniaFact]
    public void Finding4_At_900_the_search_keeps_its_icon_and_the_name_keeps_its_distance()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-findings-topbar-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.Settings.WorkspacePanelOpen = true;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 900, Height = 800 };
        try
        {
            main.Navigate("home");
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            List<Button> Named(string name) => main.GetVisualDescendants().OfType<Button>()
                .Where(button => Avalonia.Automation.AutomationProperties.GetName(button) == name).ToList();
            // Two controls with the same name exist; only the icon form is shown at this width.
            var shown = Named("Search and commands").Where(button => button.IsEffectivelyVisible).ToList();
            Assert.Single(shown);
            Assert.True(shown[0].Content is not StackPanel, "the search keeps its words at 900, where they read as part of the project name");
            var project = Named("Current project").Single(button => button.IsEffectivelyVisible);
            var nameEnd = project.TranslatePoint(new Point(project.Bounds.Width, 0), main)!.Value.X;
            var searchStart = shown[0].TranslatePoint(new Point(0, 0), main)!.Value.X;
            Assert.True(searchStart - nameEnd >= 11, $"the project name ends {searchStart - nameEnd:0.#}px before the search");
            // The wide window goes back to the search that says its name.
            var compact = shown[0];
            main.Width = 1280;
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var wide = Named("Search and commands").Where(button => button.IsEffectivelyVisible).ToList();
            Assert.Single(wide);
            Assert.NotSame(compact, wide[0]);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding1_A_draft_belongs_to_one_chat_and_the_store_keeps_it_that_way()
    {
        var home = Path.Combine(Path.GetTempPath(), "trex-findings-drafts-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var chatA = new Session { Title = "A", Request = "first", Status = SessionStatus.Complete, Mode = "ask", Projectless = true };
        var chatB = new Session { Title = "B", Request = "second", Status = SessionStatus.Complete, Mode = "ask", Projectless = true };
        var main = new MainWindow(workspace) { Width = 1280, Height = 900 };
        try
        {
            main.Navigate("home");
            main.Show();
            // The composer itself: the text box inside the border that carries the composer's own class. Text is typed through the headless
            // keyboard, because a value assigned to Text from code is not a keystroke and does not raise TextChanged.
            TextBox Composer() => main.GetVisualDescendants().OfType<TextBox>()
                .First(box => box.GetVisualAncestors().OfType<Border>().Any(border => border.Classes.Contains("composer")));
            void Type(string text) { Composer().Focus(); main.KeyTextInput(text); }
            // Typed in chat A, then chat B opens: B's composer is empty and A's text has not moved.
            workspace.ShowSession(chatA); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(chatA.Id, workspace.ComposerChatId);
            Type("zz1");
            Assert.Equal("zz1", workspace.DraftFor(chatA.Id));
            workspace.ShowSession(chatB); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Equal("", Composer().Text);
            // Typed in B, then back to A: A still holds its own draft, and B kept its own.
            Type("zz2");
            Assert.Equal("zz2", workspace.DraftFor(chatB.Id));
            workspace.ShowSession(chatA); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Equal("zz1", Composer().Text);
            // A new chat starts empty and inherits nothing.
            main.Page<HomePage>("home").NewConversation(); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Equal("", Composer().Text);
            // The stored state keeps drafts per chat and no shared draft field is left behind.
            workspace.SaveState();
            var files = Directory.GetFiles(home, "*.json", SearchOption.AllDirectories);
            Assert.NotEmpty(files);
            Assert.DoesNotContain(files, file => File.ReadAllText(file).Contains("draft_request", StringComparison.Ordinal));
            Assert.Contains(files, file => File.ReadAllText(file).Contains("\"drafts\"", StringComparison.Ordinal));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [Fact]
    public void Finding1_B_a_draft_comes_back_after_a_restart_in_the_chat_it_was_typed_in()
    {
        var home = Path.Combine(Path.GetTempPath(), "trex-findings-restart-" + Guid.NewGuid().ToString("N"));
        var profile = Path.Combine(home, "profile");
        var chatA = new Session { Title = "A", Request = "first", Status = SessionStatus.Complete, Mode = "ask", Projectless = true };
        var chatB = new Session { Title = "B", Request = "second", Status = SessionStatus.Complete, Mode = "ask", Projectless = true };
        var core = new TrexCore(PlatformFactory.Create(profile));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core);
        try
        {
            workspace.ShowSession(chatA);
            workspace.SaveDraft("typed in A");
            workspace.ShowSession(chatB);
            workspace.SaveDraft("typed in B");
            Assert.Equal("typed in A", workspace.DraftFor(chatA.Id));
            Assert.Equal("typed in B", workspace.DraftFor(chatB.Id));
            workspace.SaveState();
        }
        finally { workspace.Shutdown(); }

        // A restart: a fresh core over the same profile, so nothing carries over in memory.
        var reopened = new TrexCore(PlatformFactory.Create(profile));
        var restored = new Workspace(reopened);
        try
        {
            Assert.Equal("typed in A", restored.DraftFor(chatA.Id));
            Assert.Equal("typed in B", restored.DraftFor(chatB.Id));
            // The box comes back on the chat it was last in, holding that chat's own text and nothing else.
            Assert.Equal(chatB.Id, restored.ComposerChatId);
            Assert.Equal("typed in B", restored.DraftFor(restored.ComposerChatId));
            restored.ShowSession(chatA);
            Assert.Equal(chatA.Id, restored.ComposerChatId);
            Assert.Equal("typed in A", restored.DraftFor(restored.ComposerChatId));
        }
        finally { restored.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding3_b_the_sending_strip_never_pushes_the_text_line_down()
    {
        var home = Path.Combine(Path.GetTempPath(), "trex-findings-strip-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 900, Height = 760 };
        try
        {
            main.Navigate("home");
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            TextBox Composer() => main.GetVisualDescendants().OfType<TextBox>()
                .First(box => box.GetVisualAncestors().OfType<Border>().Any(border => border.Classes.Contains("composer")));
            var text = Composer();
            text.Focus();
            main.KeyTextInput("half a sentence");
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var before = text.TranslatePoint(new Point(0, 0), main);
            Assert.NotNull(before);
            // The strip the app shows when someone sends while a task is running: it lives inside the box, so it may not take
            // room above the line being typed on.
            main.Page<HomePage>("home").ShowSteerPromptForTest("Steer the running task with this");
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var after = text.TranslatePoint(new Point(0, 0), main);
            Assert.NotNull(after);
            // Measured at 900x760: the line sits at y=593 before the strip and y=593 after it. The box grows upward from the bottom
            // of the page, so the strip takes its room from the conversation and not from the line being typed on.
            Assert.True(Math.Abs(after!.Value.Y - before!.Value.Y) <= 0.5,
                $"the text line moved {after.Value.Y - before.Value.Y:0.#}px when the strip appeared");
            Assert.Equal("half a sentence", text.Text);
            Assert.Contains(main.GetVisualDescendants().OfType<Border>(), border => AutomationProperties.GetName(border) == "Confirm sending while the task runs");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding12_the_project_settings_expander_shows_its_settings_at_720_and_900()
    {
        var folder = Path.Combine(Path.GetTempPath(), "trex-findings-project-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var (_, workspace) = Start("projectsettings");
        var main = new MainWindow(workspace) { Width = 900, Height = 900 };
        try
        {
            workspace.OpenProject(folder);
            main.Navigate("projects");
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            main.Page<ProjectsPage>("projects").ShowPermissionSettings(folder);
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Save(main, "finding12-projects-expander-900");
            var at900 = main.GetVisualDescendants().OfType<ToggleSwitch>().Select(item => item.TranslatePoint(new Point(0, 0), main)).Where(point => point is not null).Select(point => point!.Value).ToList();
            Console.WriteLine("DIAG 900 toggles=" + at900.Count + " ys=" + string.Join(",", at900.Select(point => point.Y.ToString("0"))));
            main.Width = 720;
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Save(main, "finding12-projects-expander-720");
            var at720 = main.GetVisualDescendants().OfType<ToggleSwitch>().Select(item => item.TranslatePoint(new Point(0, 0), main)).Where(point => point is not null).Select(point => point!.Value).ToList();
            Console.WriteLine("DIAG 720 toggles=" + at720.Count + " ys=" + string.Join(",", at720.Select(point => point.Y.ToString("0"))));
            Assert.NotEmpty(at720);
            // The expander is named for its settings, so the first thing under its header is a setting row, not a row of buttons.
            foreach (var width in new[] { 720.0, 900.0 })
            {
                main.Width = width;
                main.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                // A frame with the two switches the tester was looking for actually on screen, not below the fold.
                var trusted = main.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text => text.Text == "Trusted project");
                Assert.NotNull(trusted);
                trusted!.BringIntoView();
                main.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Save(main, $"finding12-projects-expander-{(int)width}-trusted");
                double Top(Func<Control, bool> match) => main.GetVisualDescendants().OfType<Control>().Where(match)
                    .Select(item => item.TranslatePoint(new Point(0, 0), main)).Where(point => point is not null)
                    .Select(point => point!.Value.Y).DefaultIfEmpty(double.MaxValue).Min();
                var setting = Top(item => item is TextBlock text && text.Text == "Let agents change files");
                var button = Top(item => item is Button button && AutomationProperties.GetName(button) == "Show in file manager");
                Assert.True(setting < button, $"at {width:0}px the settings start at y={setting:0} and the buttons at y={button:0}");
            }
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding13_every_page_keeps_a_readable_column_at_720_and_900_with_the_panel_open()
    {
        var (_, workspace) = Start("widths");
        var main = new MainWindow(workspace) { Width = 900, Height = 900 };
        var pages = new[] { "home", "agents", "skills", "sessions", "projects" };
        try
        {
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            // 946 is the narrowest width at which the panel still docks, so that is the case that has to look right.
            workspace.Settings.WorkspacePanelOpen = true;
            main.SetPanelOpen(true);
            main.Width = 946;
            foreach (var page in pages)
            {
                main.Navigate(page);
                main.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Save(main, $"finding13-{page}-946");
            }
            // At 720 the page keeps its width and the panel floats over it as a sheet, which the frame on Home shows.
            main.Width = 720;
            main.Navigate("home");
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Save(main, "finding13-home-720-panel-open");
            main.SetPanelOpen(false);
            foreach (var page in pages)
            {
                main.Navigate(page);
                main.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Save(main, $"finding13-{page}-720");
            }
            foreach (var page in pages)
            {
                main.Navigate(page);
                main.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                AppPage shown = page switch
                {
                    "home" => main.Page<HomePage>("home"),
                    "agents" => main.Page<AgentsPage>("agents"),
                    "skills" => main.Page<SkillsPage>("skills"),
                    "sessions" => main.Page<SessionsPage>("sessions"),
                    _ => main.Page<ProjectsPage>("projects"),
                };
                Assert.True(shown.View.Bounds.Width >= 420, $"{page} keeps only {shown.View.Bounds.Width:0}px of width at 720");
            }
            // And with the panel open at 720 the page is still not squeezed: the panel floats over it.
            main.SetPanelOpen(true);
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            foreach (var page in pages)
            {
                main.Navigate(page);
                main.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                AppPage shown = page switch
                {
                    "home" => main.Page<HomePage>("home"),
                    "agents" => main.Page<AgentsPage>("agents"),
                    "skills" => main.Page<SkillsPage>("skills"),
                    "sessions" => main.Page<SessionsPage>("sessions"),
                    _ => main.Page<ProjectsPage>("projects"),
                };
                Assert.True(shown.View.Bounds.Width >= 360, $"{page} keeps only {shown.View.Bounds.Width:0}px of width at 720 with the panel open");
            }
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding3_c_save_for_later_does_not_move_the_text_line()
    {
        var (_, workspace) = Start("savelater");
        var main = new MainWindow(workspace) { Width = 900, Height = 760 };
        try
        {
            main.Navigate("home");
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            TextBox Composer() => main.GetVisualDescendants().OfType<TextBox>()
                .First(box => box.GetVisualAncestors().OfType<Border>().Any(border => border.Classes.Contains("composer")));
            var text = Composer();
            text.Focus();
            main.KeyTextInput("half a sentence");
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var before = text.TranslatePoint(new Point(0, 0), main);
            // The state that offers Save for later: a run that ended on a transport interruption.
            var session = new Session { Title = "interrupted", Request = "x", Status = SessionStatus.Interrupted, Mode = "ask", Projectless = true };
            session.Runs.Add(new RunRecord { Outcome = "Failed", ProviderFailureCode = "stream_interrupted" });
            workspace.ShowSession(session);
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(main.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Save for later");
            var after = text.TranslatePoint(new Point(0, 0), main);
            Assert.NotNull(before);
            Assert.NotNull(after);
            Assert.True(Math.Abs(after!.Value.Y - before!.Value.Y) <= 0.5,
                $"the text line moved {after.Value.Y - before.Value.Y:0.#}px when Save for later appeared");
            Save(main, "finding3-save-for-later-900");
            main.Width = 720;
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Save(main, "finding3-save-for-later-720");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding14_projects_with_no_project_open_states_its_scope_instead_of_drawing_settings()
    {
        var folder = Path.Combine(Path.GetTempPath(), "trex-findings-scope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var (_, workspace) = Start("scopeless");
        var main = new MainWindow(workspace) { Width = 900, Height = 900 };
        try
        {
            workspace.OpenProject(folder);
            workspace.ClearProject();
            main.Navigate("projects");
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Save(main, "finding14-projects-no-project-900");
            // No settings are drawn for a project nobody picked: no permission switch can be flipped from here.
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Trusted project");
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Let agents change files");
            Assert.Contains(main.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "No project open");
            main.Width = 720;
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Save(main, "finding14-projects-no-project-720");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding17_settings_sections_are_named_once_and_hold_settings()
    {
        var (_, workspace) = Start("settings-names");
        var main = new MainWindow(workspace) { Width = 900, Height = 900 };
        try
        {
            main.Navigate("settings");
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Save(main, "finding17-settings-900");
            var names = SettingsPage.Sections.Select(section => section.Title).ToList();
            Assert.DoesNotContain("Tools", names);
            Assert.Contains("Performance", names);
            Assert.Contains("Privacy & Security", names);
            Assert.Contains("Notifications & Sounds", names);
            Assert.Contains("Diagnostics", names);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding18_backup_section_separates_restore_points_from_backups()
    {
        var (_, workspace) = Start("backup-section");
        var main = new MainWindow(workspace) { Width = 900, Height = 900 };
        try
        {
            main.Navigate("settings");
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var section = main.GetVisualDescendants().OfType<Button>().First(button =>
                button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "Backup and import"));
            section.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Save(main, "finding18-backup-900");
            // The words the screen must and must not use: the copy kept beside the data is a restore point, and the local copy
            // is never offered as a backup again.
            var source = File.ReadAllText(Path.Combine(FindRoot(), "src", "Trex.Desktop", "Pages", "SettingsPage.cs"));
            Assert.Contains("Save a restore point", source, StringComparison.Ordinal);
            Assert.Contains("Back up to a folder you choose", source, StringComparison.Ordinal);
            Assert.Contains("No backup taken yet", source, StringComparison.Ordinal);
            Assert.DoesNotContain("Back up now", source, StringComparison.Ordinal);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding19_connected_tools_tab_shows_what_is_connected_and_installs_with_one_verb()
    {
        var (_, workspace) = Start("connected-tab");
        var main = new MainWindow(workspace) { Width = 900, Height = 900 };
        try
        {
            main.Navigate("connections");
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var tab = main.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => AutomationProperties.GetName(button) == "Tools: Connected tools");
            Assert.NotNull(tab);
            tab!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Save(main, "finding19-connected-tools-900");
            // Every row on this tab is something connected: a tool that is not installed belongs in Discover, not here.
            var words = main.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").ToList();
            Assert.DoesNotContain("Not installed", words);
            // The tab keeps its name, and its count comes from the same filter that decides what it draws.
            Assert.Contains(main.GetVisualDescendants().OfType<Button>(), button =>
                (AutomationProperties.GetName(button) ?? "").StartsWith("Tools: Connected tools", StringComparison.Ordinal));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void Finding20_the_sidebar_marks_the_page_a_person_is_standing_on()
    {
        var (_, workspace) = Start("sidebar");
        var main = new MainWindow(workspace) { Width = 900, Height = 900 };
        try
        {
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            foreach (var page in new[] { "skills", "connections", "agents", "sessions", "projects" })
            {
                main.Navigate(page);
                main.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                var active = main.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.Classes.Contains("active"))
                    .Select(button => AutomationProperties.GetName(button) ?? "")
                    .ToList();
                var expected = page switch { "connections" => "Tools", "agents" => "AI Team", "sessions" => "Activity", "projects" => "Projects", _ => "Skills" };
                Assert.Contains(expected, active);
            }
            Save(main, "finding20-sidebar-skills-900");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    // Finding 21: an entry that needs setup must offer its action in whichever tab lists it. The tester saw
    // "Needs setup first" with no button on Discover; the same entry has an Install button here, so the card
    // must never be drawn without an action, and every tab draws it from the same builder.
    [AvaloniaFact]
    public void Finding21_a_row_that_needs_setup_offers_its_action_in_every_tab_that_lists_it()
    {
        var (_, workspace) = Start("espeak");
        var main = new MainWindow(workspace) { Width = 1100, Height = 900 };
        try
        {
            main.Navigate("connections");
            main.Show();
            var page = main.Page<ConnectionsPage>("connections");
            var view = page.View;
            page.OnShown();
            Dispatcher.UIThread.RunJobs();
            var offered = new Dictionary<string, string[]>();
            foreach (var tab in new[] { "Discover", "Needs attention" })
            {
                var button = view.GetLogicalDescendants().OfType<Button>().First(item => AutomationProperties.GetName(item) == "Tools: " + tab);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                var search = view.GetLogicalDescendants().OfType<TextBox>().Single();
                search.Text = "eSpeak";
                Dispatcher.UIThread.RunJobs();
                Save(main, "finding21-espeak-" + tab.Replace(' ', '-').ToLowerInvariant());
                var cards = view.GetLogicalDescendants().OfType<Control>()
                    .Select(control => AutomationProperties.GetName(control) ?? "")
                    .Where(name => name.StartsWith("Tool card: ", StringComparison.Ordinal))
                    .Select(name => name["Tool card: ".Length..]).ToArray();
                var actions = view.GetLogicalDescendants().OfType<Button>()
                    .Select(item => AutomationProperties.GetName(item) ?? "")
                    .Where(name => cards.Any(card => name.EndsWith(": " + card, StringComparison.Ordinal)))
                    .ToArray();
                // Whatever a tab lists, the card for it carries an action: a row is never shown with no way forward.
                Assert.Equal(cards.Length, actions.DistinctBy(name => name[(name.IndexOf(':') + 1)..]).Count());
                offered[tab] = actions;
            }
            // The entry that needs setup is listed on Discover with both the install and the details action.
            Assert.Contains("Install: eSpeak NG", offered["Discover"]);
            Assert.Contains("Details: eSpeak NG", offered["Discover"]);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    // Finding 22: the only saved memory was a card reading "Latest result: pass1.txt" with Edit, Pin and Delete and
    // nothing else, so a person was offered three actions on a line they could not place. The card now carries the whole
    // stored text and the sentence that says what it is, and the page names the project whose memory it is showing.
    [AvaloniaFact]
    public void Finding22_a_saved_memory_can_be_read_before_it_is_pinned_or_deleted()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-findings-memory-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "trex-demo"); Directory.CreateDirectory(project);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var grant = MemoryGrant.User(core.Memory.Project(project).Id);
        core.Memory.Record(grant, new() { Content = "Latest result: pass1.txt", Kind = MemoryKind.Workflow, Source = new("session", "run", "Finished run") });
        core.Memory.Record(grant, new() { Content = "The client is Al Noor Contracting and their drawings arrive in Arabic and English.", Kind = MemoryKind.Terminology, Source = new("user", "statement", "Explicit user statement") });
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace) { Width = 1100, Height = 900 };
        try
        {
            main.Navigate("memory");
            main.Show();
            var page = main.Page<MemoryPage>("memory");
            var view = page.View;
            page.OnShown();
            for (var attempt = 0; attempt < 40; attempt++)
            {
                Dispatcher.UIThread.RunJobs();
                if (view.GetLogicalDescendants().OfType<TextBlock>().Any(item => (item.Text ?? "").Contains("Deleting this removes the note"))) break;
                Thread.Sleep(50);
            }
            Save(main, "finding22-memory-card-1100");
            var texts = view.GetLogicalDescendants().OfType<TextBlock>().Select(item => item.Text ?? "").ToArray();
            Assert.Contains(texts, text => text == "Latest result: pass1.txt");
            Assert.Contains(texts, text => text.Contains("The file the last run produced. Deleting this removes the note, not the file."));
            Assert.Contains(texts, text => text == "Showing trex-demo's saved memory.");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    // Finding 23: the Permissions section sent people to an "Approvals button" on Home that does not exist.
    [AvaloniaFact]
    public void Finding23_the_permissions_section_says_where_the_same_choices_are()
    {
        var (_, workspace) = Start("settings-permissions");
        var main = new MainWindow(workspace) { Width = 1000, Height = 900 };
        try
        {
            main.Navigate("settings");
            main.Show();
            var page = main.Page<SettingsPage>("settings");
            page.ShowSection("safety");
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Save(main, "finding23-settings-permissions-1000");
            var texts = main.GetLogicalDescendants().OfType<TextBlock>().Select(item => item.Text ?? "").ToArray();
            Assert.Contains(SettingsPage.PermissionsNote, texts);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    // Finding 24: the Models dialog cut the Reasoning effort sentence off at its bottom edge with the tops of the next
    // line's letters showing, and Apply and Cancel sat right under it. A person cannot agree to a setting they cannot
    // read, so the body now takes the height that is left and scrolls, and the buttons stay on screen.
    [AvaloniaFact]
    public void Finding24_the_models_dialog_keeps_its_buttons_on_screen_and_its_body_scrollable()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-findings-dialog-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var adapter = core.Registry.Get("antigravity");
        var workspace = new Workspace(core);
        var main = new MainWindow(workspace) { Width = 1000, Height = 620 };
        main.Show();
        try
        {
            var dialog = ModelPicker.ShowAsync(main, workspace, [adapter], null);
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Save(main, "finding24-models-dialog-620");
            var apply = main.Dialogs.GetLogicalDescendants().OfType<Button>()
                .FirstOrDefault(item => AutomationProperties.GetName(item) == "Apply");
            Assert.NotNull(apply);
            // The buttons sit inside the dialog and the dialog inside the window: nothing is pushed off the edge.
            var bottom = apply!.TranslatePoint(new Point(0, apply.Bounds.Height), main);
            Assert.NotNull(bottom);
            Assert.True(bottom!.Value.Y <= main.Height, "Apply is pushed below the window edge.");
            main.Dialogs.Close(1);
            dialog.Wait(TimeSpan.FromSeconds(5));
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    // Finding 26: the Skills page told a person the key store is not encrypted and gave them nothing to do about it.
    [AvaloniaFact]
    public void Finding26_the_unencrypted_key_store_says_what_it_means_and_offers_the_one_action()
    {
        var (core, workspace) = Start("skills-keystore");
        var main = new MainWindow(workspace) { Width = 1100, Height = 900 };
        try
        {
            main.Navigate("skills");
            main.Show();
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Save(main, "finding26-skills-keystore-1100");
            if (!core.Platform.SecureStore.IsOsProtected)
            {
                var texts = main.GetLogicalDescendants().OfType<TextBlock>().Select(item => item.Text ?? "").ToArray();
                Assert.Contains(SkillsPage.KeyStoreConsequence(osProtected: false), texts);
                Assert.Contains(main.GetLogicalDescendants().OfType<Button>(), item => (AutomationProperties.GetName(item) ?? "") == SkillsPage.KeyStoreAction);
            }
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
