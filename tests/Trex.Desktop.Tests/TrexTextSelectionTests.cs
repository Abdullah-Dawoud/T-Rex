using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexTextSelectionTests
{
    [AvaloniaFact]
    public async Task Pointer_drag_spans_wrapped_lines_paragraphs_unicode_and_fenced_code_and_copies_exact_text()
    {
        const string source = "# T-Rex response\n\nFirst **formatted** paragraph wraps across several visual lines at a narrow reading width. Keep punctuation: (one), two; three!\n\nArabic العربية مع English, ١٢٣ and 123.\n\n```csharp\nvar path = @\"C:\\Trex\\ملفات\\logo.png\";\n    Console.WriteLine(\"مرحبا world!\");\n```\n\nLast paragraph.";
        const string expected = "T-Rex response\n\nFirst formatted paragraph wraps across several visual lines at a narrow reading width. Keep punctuation: (one), two; three!\n\nArabic العربية مع English, ١٢٣ and 123.\n\nvar path = @\"C:\\Trex\\ملفات\\logo.png\";\n    Console.WriteLine(\"مرحبا world!\");\n\nLast paragraph.";
        var answer = Markdown.View(source, 340);
        var host = new Window { Width = 500, Height = 900, Content = new Border { Padding = new Thickness(24), Child = answer } };
        host.Show(); host.UpdateLayout();
        try
        {
            // Prose and code stand in blocks of their own; the drag runs from the first word of one to the last of the other.
            var blocks = AnswerSelection.Blocks(answer);
            Assert.Equal(3, blocks.Count);
            var (prose, code) = (blocks[0], blocks[2]);
            var first = prose.TextLayout.HitTestTextPosition(0);
            var last = code.TextLayout.TextLines.Count > 0 ? code.TextLayout.HitTestTextPosition(code.Inlines!.Text!.Length - 1) : default;
            var start = prose.TranslatePoint(new Point(first.X, first.Y + first.Height / 2), host)!.Value;
            var end = code.TranslatePoint(new Point(code.Bounds.Width - 1, last.Y + last.Height / 2), host)!.Value;
            host.MouseDown(start, MouseButton.Left);
            for (var step = 1; step <= 12; step++) host.MouseMove(start + (end - start) * (step / 12.0), RawInputModifiers.LeftMouseButton);
            host.MouseUp(end, MouseButton.Left);
            Assert.True(prose.IsFocused);
            await CopyKey(host);
            Assert.Equal(expected, await host.Clipboard!.TryGetTextAsync());
            Capture(host, "selection-mixed-paragraph-code");

            // Keyboard scope is one answer, not the prompt or another answer.
            foreach (var block in blocks) block.ClearSelection();
            SendKey(host, Key.A, RawInputModifiers.Control);
            Assert.Equal(expected, AnswerSelection.Selected((Panel)answer));
            host.MouseDown(start + new Vector(2, 0), MouseButton.Right); host.MouseUp(start + new Vector(2, 0), MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Assert.True(prose.ContextMenu!.IsOpen);
            var copy = prose.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Header as string == "Copy");
            Assert.True(copy.IsEnabled);
            copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(expected, await host.Clipboard!.TryGetTextAsync());
            prose.ContextMenu.Close();

            // A plain click starts anew: nothing stays selected in the other block.
            host.MouseDown(start, MouseButton.Left); host.MouseUp(start, MouseButton.Left);
            Assert.True(string.IsNullOrEmpty(code.SelectedText));
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public async Task Word_and_reverse_line_drag_copy_only_selected_scope()
    {
        var document = Kit.Selectable("alpha beta gamma\nSecond line: punctuation !?", "body");
        var host = new Window { Width = 500, Height = 240, Content = new Border { Padding = new Thickness(24), Child = document } };
        host.Show(); host.UpdateLayout();
        try
        {
            Point Position(int index)
            {
                var rect = document.TextLayout.HitTestTextPosition(index);
                return document.TranslatePoint(new Point(rect.X + .1, rect.Y + rect.Height / 2), host)!.Value;
            }
            host.MouseDown(Position(6), MouseButton.Left);
            host.MouseMove(Position(10), RawInputModifiers.LeftMouseButton);
            host.MouseUp(Position(10), MouseButton.Left);
            Assert.Equal("beta", document.SelectedText);
            await CopyKey(host); Assert.Equal("beta", await host.Clipboard!.TryGetTextAsync());
            Capture(host, "selection-reverse-diagnostic");

            // Move backward from the end of a later line; the selection keeps
            // its logical order and does not absorb the preceding paragraph.
            document.ClearSelection();
            var last = document.TextLayout.HitTestTextPosition(document.Text!.Length - 1);
            var lineEnd = document.TranslatePoint(new Point(last.Right, last.Y + last.Height / 2), host)!.Value;
            host.MouseDown(lineEnd, MouseButton.Left);
            host.MouseMove(Position(17), RawInputModifiers.LeftMouseButton);
            host.MouseUp(Position(17), MouseButton.Left);
            Assert.Equal("Second line: punctuation !?", document.SelectedText);
            await CopyKey(host); Assert.Equal(document.SelectedText, await host.Clipboard!.TryGetTextAsync());
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public async Task A_copied_list_keeps_its_numbers_and_a_copied_table_its_columns()
    {
        var answer = Markdown.View("Steps:\n1. Open it\n2. Listen\n   - loud\n\n| Name | Size |\n|---|---|\n| a | 1 MB |", 500);
        var host = new Window { Width = 650, Height = 400, Content = answer };
        host.Show(); host.UpdateLayout();
        try
        {
            AnswerSelection.Blocks(answer)[0].Focus();
            SendKey(host, Key.A, RawInputModifiers.Control);
            await CopyKey(host);
            Assert.Equal("Steps:\n\n1. Open it\n2. Listen\n  - loud\n\nName\tSize\na\t1 MB", await host.Clipboard!.TryGetTextAsync());
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public void A_line_break_tag_breaks_the_line_and_is_shown_as_written_only_in_code()
    {
        var answer = Markdown.View("First<br>second\n<br/>\nthird `a<br>b`", 500);
        var host = new Window { Width = 650, Height = 400, Content = answer };
        host.Show(); host.UpdateLayout();
        try
        {
            var text = string.Concat(answer.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text));
            Assert.Equal("First\nsecond\n\nthird a<br>b", text);
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public async Task Long_answer_selection_keeps_newlines_and_whitespace_without_editing_or_submitting()
    {
        var source = string.Join("\n\n", Enumerable.Range(0, 180).Select(index => $"Paragraph {index}: العربية / English.\n    Significant whitespace {index}."));
        var answer = Markdown.View(source, 500);
        var prompt = new TextBox { Text = "Unsent prompt" };
        var host = new Window { Width = 650, Height = 700, Content = new DockPanel { Children = { prompt, new ScrollViewer { Content = answer } } } };
        DockPanel.SetDock(prompt, Dock.Bottom);
        host.Show(); host.UpdateLayout();
        try
        {
            var document = Assert.Single(answer.GetVisualDescendants().OfType<SelectableTextBlock>());
            document.Focus(); SendKey(host, Key.A, RawInputModifiers.Control);
            await CopyKey(host);
            Assert.Equal(source, await host.Clipboard!.TryGetTextAsync());
            host.KeyTextInput("must not edit output"); SendKey(host, Key.Enter);
            Assert.Equal(source, document.SelectedText);
            Assert.Equal("Unsent prompt", prompt.Text);
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public async Task Expanded_error_details_use_same_selection_and_clipboard_actions()
    {
        var error = new IOException("Cannot read C:\\Trex\\ملفات\\logo.png\nPermission denied.\nRetry after fixing access.");
        var view = CapabilityFailureView.Build(error, "Read file");
        var host = new Window { Width = 780, Height = 650, Content = new Border { Padding = new Thickness(24), Child = view } };
        host.Show(); host.UpdateLayout();
        try
        {
            var details = Assert.Single(view.GetVisualDescendants().OfType<Expander>());
            details.IsExpanded = true; host.UpdateLayout();
            var document = Assert.Single(details.GetVisualDescendants().OfType<SelectableTextBlock>());
            document.Focus(); SendKey(host, Key.A, RawInputModifiers.Control);
            await CopyKey(host);
            Assert.Equal(document.Text, await host.Clipboard!.TryGetTextAsync());
            Assert.Contains("Permission denied.\nRetry", document.SelectedText);
            Capture(host, "selection-expanded-error");
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public async Task Home_retains_history_and_user_selection_across_same_session_refresh_and_exposes_complete_old_answers()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-selection-home-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root)); core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false; core.Settings.EnabledAgents = [];
        var oldAnswer = string.Join("\n\n", Enumerable.Range(0, 180).Select(index => $"Historical paragraph {index}: English and العربية remain selectable."));
        var prior = new Session { Id = "selection-prior", Projectless = true, Request = "Previous question", Mode = "ask", Status = SessionStatus.Complete,
            Outcome = new() { Headline = "Previous answer", Reason = oldAnswer } };
        Assert.True(core.Sessions.Save(prior));
        var current = new Session { Id = "selection-current", ContinuedFrom = prior.Id, Projectless = true, Request = "Current question العربية", Mode = "ask", Status = SessionStatus.Complete,
            Outcome = new() { Headline = "Current answer", Reason = "Current complete answer." } };
        var workspace = new Workspace(core); var window = new MainWindow(workspace) { Width = 1100, Height = 900 };
        try
        {
            workspace.ShowSession(current); window.Show(); window.Navigate("home"); window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var history = window.GetVisualDescendants().OfType<Expander>().Single(item => item.Header?.ToString()?.StartsWith("Read full answer") == true);
            history.IsExpanded = true; window.UpdateLayout();
            var oldDocument = history.GetVisualDescendants().OfType<SelectableTextBlock>().Single(item => item.Inlines?.Text == oldAnswer);
            Assert.True(oldDocument.Focus()); SendKey(window, Key.A, RawInputModifiers.Control);
            Assert.Equal(oldAnswer, oldDocument.SelectedText);
            workspace.ShowSession(current); window.UpdateLayout();
            Assert.Same(history, window.GetVisualDescendants().OfType<Expander>().Single(item => item.Header?.ToString()?.StartsWith("Read full answer") == true));
            Assert.Same(oldDocument, history.GetVisualDescendants().OfType<SelectableTextBlock>().Single(item => item.Inlines?.Text == oldAnswer));
            Assert.Equal(oldAnswer, oldDocument.SelectedText);
            await CopyKey(window); Assert.Equal(oldAnswer, await window.Clipboard!.TryGetTextAsync());
            var request = window.GetVisualDescendants().OfType<SelectableTextBlock>().Single(item => item.Text == current.Request);
            request.Focus(); SendKey(window, Key.A, RawInputModifiers.Control);
            workspace.ShowSession(current); window.UpdateLayout();
            Assert.Same(request, window.GetVisualDescendants().OfType<SelectableTextBlock>().Single(item => item.Text == current.Request));
            Assert.Equal(current.Request, request.SelectedText);
        }
        finally { window.Close(); workspace.Shutdown(); }
    }

    private static void SendKey(Window host, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        host.KeyPress(key, modifiers, PhysicalKey.None, null);
        host.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task CopyKey(Window host)
    {
        SendKey(host, Key.C, RawInputModifiers.Control);
        await Task.Yield(); Dispatcher.UIThread.RunJobs();
    }

    private static void Capture(Window host, string name)
    {
        host.UpdateLayout();
        using var frame = host.CaptureRenderedFrame();
        frame!.Save(Path.Combine(OutputDirectory(), name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static string OutputDirectory()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        var output = Path.Combine(root!.FullName, ".tmp", "trex-universal-visuals"); Directory.CreateDirectory(output);
        return output;
    }
}

