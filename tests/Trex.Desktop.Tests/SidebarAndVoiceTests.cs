using System.Globalization;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class SidebarAndVoiceTests
{
    private static (TrexCore Core, Workspace Workspace, MainWindow Main) Start(string name)
    {
        var home = Path.Combine(Path.GetTempPath(), name + "-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home)); core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null);
        return (core, workspace, new MainWindow(workspace));
    }

    private static List<Button> Buttons(Control root) => root.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToList();
    private static Button Named(Control root, string name) => Assert.Single(Buttons(root), button => AutomationProperties.GetName(button) == name);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Pump(Func<bool> done)
    {
        for (var i = 0; i < 80 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(40); }
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void The_header_has_search_and_collapse_buttons_and_no_permanent_search_box()
    {
        var (_, workspace, main) = Start("sbhead");
        try
        {
            main.Show(); main.UpdateLayout();
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<TextBox>(), box => box.IsEffectivelyVisible && box.PlaceholderText == "Search conversations");
            var search = Named(main, "Search conversations");
            var toggle = Named(main, "Collapse or expand the sidebar");
            Assert.Same(search.Parent, toggle.Parent);
            Assert.True(Grid.GetColumn(toggle) > Grid.GetColumn(search)); // the toggle is the far-right button
            Click(search); main.UpdateLayout();
            Assert.Single(main.GetVisualDescendants().OfType<TextBox>(), box => box.IsEffectivelyVisible && box.PlaceholderText == "Search conversations");
            Click(search); main.UpdateLayout();
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<TextBox>(), box => box.IsEffectivelyVisible && box.PlaceholderText == "Search conversations");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void The_toggle_collapses_the_sidebar_to_a_48px_icon_rail_and_expands_it_again_on_click_only()
    {
        var (_, workspace, main) = Start("sbrail");
        try
        {
            main.Show(); main.UpdateLayout();
            var toggle = Named(main, "Collapse or expand the sidebar");
            var wide = main.GetVisualDescendants().OfType<Border>().First(border => border.Width == 246);
            Click(toggle); main.UpdateLayout();
            Assert.True(main.SidebarCollapsed);
            Assert.Equal(48, wide.Width);
            var visible = Buttons(main).Select(AutomationProperties.GetName).ToList();
            foreach (var page in new[] { "Home", "Projects", "Memory", "Settings" }) Assert.Contains(page, visible);
            Assert.DoesNotContain("Search conversations", visible);
            Assert.DoesNotContain("New chat", visible);
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<ConversationList>(), list => list.IsEffectivelyVisible);
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == "Downloads"); // icons only
            Click(Named(main, "Collapse or expand the sidebar")); main.UpdateLayout();
            Assert.False(main.SidebarCollapsed);
            Assert.Equal(246, wide.Width);
            Assert.Contains(main.GetVisualDescendants().OfType<ConversationList>(), list => list.IsEffectivelyVisible);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Folder_and_Chats_headers_keep_the_title_left_and_the_chevron_on_the_right()
    {
        var (core, workspace, main) = Start("sbchev");
        try
        {
            core.Sessions.Save(new Session { Projectless = true, Title = "Hello there", Messages = [new() { From = "User", Text = "hi" }] });
            main.Show(); main.UpdateLayout();
            var list = main.GetVisualDescendants().OfType<ConversationList>().Single();
            list.Refresh(true);
            await Pump(() => Buttons(main).Any(button => (AutomationProperties.GetName(button) ?? "").StartsWith("Chats folder")));
            var header = Assert.Single(Buttons(main), button => (AutomationProperties.GetName(button) ?? "").StartsWith("Chats folder"));
            var row = Assert.IsType<Grid>(header.Content);
            var title = row.Children.OfType<TextBlock>().Single(text => text.Text == "Chats");
            Assert.Equal(1, Grid.GetColumn(title));                       // title next to the icon, on the left
            Assert.Contains(row.Children, child => Grid.GetColumn(child) == 4); // the chevron is the last, right-hand column
            Assert.Equal(HorizontalAlignment.Left, title.HorizontalAlignment);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    private sealed class FakeDictation : IDictation
    {
        public event Action<double>? Level;
        public event Action<string>? Partial;
        public event Action<string>? Final;
        public event Action<string>? Failed;
        public bool Paused { get; private set; }
        public int Pauses, Resumes;
        public void Start() { Level?.Invoke(0.5); Partial?.Invoke("hello wor"); }
        public void Pause() { Paused = true; Pauses++; }
        public void Resume() { Paused = false; Resumes++; }
        public Task StopAsync() { Final?.Invoke("hello world"); return Task.CompletedTask; }
        public void Cancel() { }
        public void Dispose() { _ = Failed; }
    }

    [AvaloniaFact]
    public async Task Dictation_pause_keeps_the_bar_and_done_writes_the_text_and_restores_the_toolbar()
    {
        var fake = new FakeDictation();
        DictationFactory.Override = _ => (fake, "");
        var (_, workspace, main) = Start("voice");
        try
        {
            main.Show(); main.UpdateLayout();
            Click(Named(main, "Dictate"));
            await Pump(() => Buttons(main).Any(button => AutomationProperties.GetName(button) == "Finish dictation"));
            Assert.Contains("Finish dictation", Buttons(main).Select(AutomationProperties.GetName));
            // The language toggle cycles Auto, English, Arabic and stays in the bar.
            Assert.Equal("auto", DictationOptions.Language);
            Click(Named(main, "Dictation language")); main.UpdateLayout();
            Assert.Equal("en", DictationOptions.Language);
            Click(Named(main, "Dictation language")); main.UpdateLayout();
            Assert.Equal("ar", DictationOptions.Language);
            Click(Named(main, "Dictation language")); main.UpdateLayout();
            Assert.Equal("auto", DictationOptions.Language);
            // Pause: the bar stays (now offering Resume); the toolbar chips and Send stay too.
            var pause = Buttons(main).Single(button => ToolTip.GetTip(button)?.ToString() == "Pause dictation");
            Click(pause); main.UpdateLayout();
            Assert.True(fake.Paused);
            Assert.Contains(Buttons(main), button => ToolTip.GetTip(button)?.ToString() == "Resume dictation");
            Assert.Contains("Finish dictation", Buttons(main).Select(AutomationProperties.GetName));
            Assert.Contains("Send", Buttons(main).Select(AutomationProperties.GetName));
            // The recording strip has its own row: Send and the toolbar keep real, on-screen size while dictating.
            Assert.All(Buttons(main).Where(button => AutomationProperties.GetName(button) is "Send" or "Attach files and options"),
                button => Assert.True(button.IsEffectivelyVisible && button.Bounds.Width > 0));
            Click(Buttons(main).Single(button => ToolTip.GetTip(button)?.ToString() == "Resume dictation")); main.UpdateLayout();
            Assert.False(fake.Paused);
            Assert.Contains("Finish dictation", Buttons(main).Select(AutomationProperties.GetName));
            // Done: text lands in the message box and everything is back.
            Click(Named(main, "Finish dictation"));
            var box = main.GetVisualDescendants().OfType<TextBox>().Single(item => AutomationProperties.GetName(item) == "Request");
            await Pump(() => (box.Text ?? "").Contains("hello world") && Buttons(main).Any(button => AutomationProperties.GetName(button) == "Dictate"));
            Assert.Contains("hello world", box.Text);
            var names = Buttons(main).Select(AutomationProperties.GetName).ToList();
            Assert.Contains("Dictate", names); Assert.Contains("Send", names); Assert.Contains("Attach files and options", names);
            Assert.DoesNotContain("Finish dictation", names);
        }
        finally { DictationFactory.Override = null; main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task A_recognizer_that_fails_to_start_still_leaves_the_toolbar_in_place()
    {
        DictationFactory.Override = _ => throw new InvalidOperationException("boom");
        var (_, workspace, main) = Start("voicefail");
        try
        {
            main.Show(); main.UpdateLayout();
            Click(Named(main, "Dictate"));
            await Pump(() => false);
            var names = Buttons(main).Select(AutomationProperties.GetName).ToList();
            Assert.Contains("Dictate", names); Assert.Contains("Send", names);
        }
        finally { DictationFactory.Override = null; main.Close(); workspace.Shutdown(); }
    }
}
