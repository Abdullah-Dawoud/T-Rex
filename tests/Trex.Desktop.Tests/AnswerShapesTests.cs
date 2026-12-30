using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>What an agent can answer with, and that all of it fits the width without a scroll bar.</summary>
public sealed class AnswerShapesTests
{
    private static readonly string? Frames = Environment.GetEnvironmentVariable("TREX_RUNNING_FRAMES_OUT") is { Length: > 0 } folder ? folder : null;

    private const string Everything = """
        # Which speech model fits

        **Habibi TTS** sounds the most natural. The [project page](https://example.org/habibi) has samples.

        ```stats
        Download | 1.35 GB | once
        Speed | 0.8x | real time on this card
        Licence | Free | for personal use
        ```

        ## What was done

        ```steps
        done | Python environment | habibi-tts-env
        done | PyTorch with CUDA | 2.5 GB, 9 min
        now | Speech model | 63%
        next | First sentence
        ```

        | Model | Sound | Languages | Download | Licence | Notes about running it |
        |---|---|---|---|---|---|
        | Habibi TTS | Natural | 12 dialects | 1.35 GB | Free for personal use | Needs a graphics card with at least 6 GB |
        | Piper | Clear | 30 | 60 MB | Free | Runs on any computer, also without a graphics card |

        1. Open the folder and look at `voices.json`, which holds the names of the voices and the speaker each of them belongs to
        2. Pick a voice
           - warm
           - calm
        3. Listen

        - [x] Installed
        - [ ] Tried with a long text

        ```chart
        bar: Seconds for one minute of speech
        Habibi | 48
        Piper | 6
        XTTS | 71
        ```

        ```chart
        share: Where the time went
        Download | 9
        Install | 4
        Model | 2
        ```

        ```cards
        # Habibi | best sound
        For dialects and stories.
        + Natural
        - Needs a graphics card
        # Piper | lightest
        For quick notices.
        + Works everywhere
        - Sounds flatter
        ```

        > [!WARNING]
        > The model is free for personal use only.

        ```python
        from habibi_tts import Speaker
        Speaker("warm").say("Hello, this line is long enough to need more room than a narrow window has to give it", to="hello.wav")
        ```
        """;

    private static void Settle(Window window) { for (var i = 0; i < 4; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); } }

    private static void Picture(Window window, string name)
    {
        if (Frames is null) return;
        Directory.CreateDirectory(Frames);
        Settle(window);
        using (window.CaptureRenderedFrame()) { }
        window.InvalidateVisual(); Settle(window);
        using var frame = window.CaptureRenderedFrame();
        frame!.Save(Path.Combine(Frames, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static string Words(Visual view) => string.Join("\n", AnswerSelection.Blocks(view).Select(block => block.Inlines is { Count: > 0 } inlines ? inlines.Text : block.Text));

    [AvaloniaTheory]
    [InlineData(820, false)]
    [InlineData(400, true)]
    public void Everything_an_answer_holds_fits_its_width_and_nothing_scrolls(int width, bool cards)
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var answer = Markdown.View(Everything, copy: _ => { }, link: target => target.StartsWith("http", StringComparison.Ordinal) ? () => { } : null);
        var window = new Window { Width = width, Height = 2300, Content = new Border { Padding = new Thickness(24), Child = answer, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top } };
        window.Show(); Settle(window);
        try
        {
            Picture(window, "answer-" + width);
            Assert.Empty(answer.GetVisualDescendants().OfType<ScrollViewer>());
            foreach (var block in AnswerSelection.Blocks(answer))
                Assert.True(block.TranslatePoint(new Point(block.Bounds.Width, 0), answer)!.Value.X <= answer.Bounds.Width + 1, block.Inlines?.Text ?? block.Text);
            Assert.Equal(cards, answer.GetVisualDescendants().OfType<FitTable>().Single().ShowsCards);
            var words = Words(answer);
            Assert.Contains("Runs on any computer, also without a graphics card", words);
            Assert.DoesNotContain("```", words);
            Assert.DoesNotContain("[!WARNING]", words);
            Assert.DoesNotContain("|", words);
            foreach (var name in new[] { "Key figures", "Steps", "Options", "Seconds for one minute of speech", "Warning" })
                Assert.Contains(answer.GetVisualDescendants().OfType<Control>(), control => AutomationProperties.GetName(control) == name);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void A_long_table_opens_in_place_and_a_figure_that_cannot_be_read_stays_as_written()
    {
        var text = "| Name | Size |\n|---|---|\n" + string.Join("\n", Enumerable.Range(1, 40).Select(row => $"| file {row} | {row} MB |")) + "\n\n```chart\nbar: Broken\nno number here\n```";
        var answer = Markdown.View(text);
        var window = new Window { Width = 700, Height = 1800, Content = answer };
        window.Show(); Settle(window);
        try
        {
            Assert.DoesNotContain("file 40", Words(answer));
            answer.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Show all 40 rows").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Contains("file 40", Words(answer));
            Assert.Contains("no number here", Words(answer));
        }
        finally { window.Close(); }
    }

    [Fact]
    public void An_answer_being_written_is_cut_only_where_its_parts_end()
    {
        var parts = LiveMarkdown.Parts("Intro\n\n- one\n\n- two\n\n```python\na\n\nb\n```\n\nEnd");
        Assert.Equal(["Intro", "- one\n\n- two", "```python\na\n\nb\n```", "End"], parts);
    }

    [AvaloniaFact]
    public void What_was_done_is_told_in_plain_words_without_library_files_or_inner_workings()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-story-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.EnabledAgents = []; core.Settings.CheckForUpdates = false;
        var project = Directory.CreateDirectory(Path.Combine(core.Platform.Paths.DataRoot, "work")).FullName;
        Directory.CreateDirectory(Path.Combine(project, "habibi-tts-env"));
        var at = DateTimeOffset.UtcNow.AddMinutes(-40);
        var session = new Session { Mode = "build", Project = project, Request = "Install it", CreatedAt = at, Status = SessionStatus.Cancelled, Outcome = new() { Headline = "Request cancelled.", Seconds = 2168 } };
        session.Runs.Add(new() { RunId = "r", Agent = "Claude Code", Seconds = 2165, Outcome = "Cancelled" });
        void Add(RuntimeEventKind kind, string title, string detail = "", string id = "", double after = 0, string purpose = "") => RuntimeEvents.Append(session,
            new() { Kind = kind, Source = RuntimeEventSource.Provider, Agent = "Claude Code", RunId = "r", Title = title, Detail = detail, NativeId = id, At = at.AddSeconds(after), Purpose = purpose,
                Command = kind == RuntimeEventKind.CommandStarted ? detail : "" });
        Add(RuntimeEventKind.PlanCreated, "Question execution route");
        Add(RuntimeEventKind.ToolStarted, "WebFetch: https://github.com/SWivid/Habibi-TTS", "https://github.com/SWivid/Habibi-TTS", "a", 5);
        Add(RuntimeEventKind.ToolCompleted, "WebFetch result reported", "", "a", 6);
        Add(RuntimeEventKind.CommandStarted, "PowerShell: pip", "pip install torch", "b", 10, "Install PyTorch with CUDA support");
        Add(RuntimeEventKind.Status, "Provider has been quiet", after: 200);
        Add(RuntimeEventKind.CommandCompleted, "PowerShell result reported", "", "b", 560);
        Add(RuntimeEventKind.CommandStarted, "PowerShell: pip", "& \"C:\\Users\\me\\work\\habibi-tts-env\\Scripts\\python.exe\" -m pip install habibi-tts", "c", 570);
        session.Changes.AddRange([new() { Path = "habibi-tts-env/Lib/site-packages/isympy.py", Kind = "added" }, new() { Path = "habibi-tts-env/Scripts/pip.exe", Kind = "added" },
            new() { Path = "say.py", Kind = "added", Added = 12, Removed = 0 }, new() { Path = "notes/plan.md", Kind = "modified", Added = 3, Removed = 1 }]);
        Trex.Core.Projects.LibraryFolders.Clean(session);
        Assert.Equal(["habibi-tts-env"], session.InstalledFolders);
        Assert.Equal(["say.py", "notes/plan.md"], session.Changes.Select(change => change.Path));

        Assert.Equal("Claude Code worked for 36 min. You stopped it before the end.", WorkStory.Opening(session));
        Assert.Equal(["Read github.com/SWivid/Habibi-TTS", "Install PyTorch with CUDA support", "Ran pip install habibi-tts"], WorkStory.Steps(session).Select(step => step.Text));
        Assert.Equal(550, WorkStory.Steps(session)[1].Seconds, 1);

        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace) { Width = 1100, Height = 900 };
        try
        {
            main.Show(); main.Navigate("home"); workspace.ShowSession(session); Settle(main);
            main.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Details of this answer, hidden").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(main);
            Picture(main, "what-was-done");
            var words = string.Join("\n", main.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text));
            Assert.Contains("Libraries were installed in habibi-tts-env", words);
            Assert.DoesNotContain("isympy", words);
            Assert.DoesNotContain("binary", words);
            Assert.DoesNotContain("Technical details", words);
            Assert.DoesNotContain("been quiet", words);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
