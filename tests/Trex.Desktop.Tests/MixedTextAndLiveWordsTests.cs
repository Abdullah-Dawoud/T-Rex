using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Trex.Core.Spino;
using Trex.Desktop.Pages;
using Trex.Desktop.Spino;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>Typing Arabic and English in one message, and words that show and stay in view while either side of a voice chat talks.</summary>
public sealed class MixedTextAndLiveWordsTests
{
    private static readonly string? Frames = Environment.GetEnvironmentVariable("TREX_MIXED_FRAMES_OUT") is { Length: > 0 } folder ? folder : null;

    private static void Settle(Window window) { for (var i = 0; i < 4; i++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); } }

    private static void Picture(Window window, string name)
    {
        if (Frames is null) return;
        Settle(window);
        using (window.CaptureRenderedFrame()) { }
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(Frames, name + ".png"));
    }

    private static void Type(Window window, string text) { foreach (var letter in text) window.KeyTextInput(letter.ToString()); Settle(window); }

    /// <summary>The caret and both edges of the whole text, on the line it is written on.</summary>
    private static (double Caret, double Left, double Right) Line(TextBox box)
    {
        var layout = box.GetVisualDescendants().OfType<TextPresenter>().Single().TextLayout;
        var parts = layout.HitTestTextRange(0, box.Text!.Length).ToList();
        return (layout.HitTestTextPosition(box.CaretIndex).X, parts.Min(part => part.Left), parts.Max(part => part.Right));
    }

    [AvaloniaTheory]
    [InlineData("Message Spino", true)]
    [InlineData("Request", false)]
    public void The_caret_stays_at_the_end_of_a_message_that_mixes_Arabic_and_English(string name, bool spino)
    {
        var (_, main, workspace, _, _, _) = SpinoPageTests.OpenSpinoSide();
        try
        {
            if (!spino) { main.ShowFace(false); main.Navigate("home"); }
            Settle(main);
            var box = main.GetVisualDescendants().OfType<TextBox>().Single(item => AutomationProperties.GetName(item) == name);
            box.Focus();
            // It starts with an English name, goes on in Arabic, and has English in the middle.
            Type(main, "GitHub مش");
            Assert.Equal(FlowDirection.RightToLeft, box.FlowDirection);
            foreach (var piece in new[] { " راضي", " يفتح", " من Chrome و", "لا من Edge خ", "الص" })
            {
                Type(main, piece);
                var (caret, left, _) = Line(box);
                Assert.InRange(caret, left - 1.5, left + 1.5);
            }
            Assert.Equal("GitHub مش راضي يفتح من Chrome ولا من Edge خالص", box.Text);
            Picture(main, "typing-" + (spino ? "spino" : "trex"));
            // After an English word, a space or a full stop puts the caret on the left of it, where the next Arabic word goes.
            foreach (var piece in new[] { " على Chrome ", "و Edge." })
            {
                Type(main, piece);
                var (caret, left, _) = Line(box);
                Assert.True(caret <= left + 1.5, $"{piece}: {caret} {left}");
            }
            Picture(main, "typing-end-" + (spino ? "spino" : "trex"));
            // A long English name inside keeps the line where it is.
            Type(main, " Visual Studio Code Insiders");
            Assert.Equal(FlowDirection.RightToLeft, box.FlowDirection);
            box.Text = "";
            Assert.Equal(FlowDirection.LeftToRight, box.FlowDirection);
            Type(main, "Open the page");
            Assert.Equal(FlowDirection.LeftToRight, box.FlowDirection);
            var english = Line(box);
            Assert.InRange(english.Caret, english.Right - 1.5, english.Right + 1.5);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void The_voice_chat_gives_the_words_room_and_keeps_the_newest_in_view()
    {
        var (page, main, workspace, _, _, _) = SpinoPageTests.OpenSpinoSide();
        try
        {
            page.ShowSection("Voice chat");
            var host = new Window { Width = 900, Height = 760, Content = null };
            main.Content = null; host.Content = page.VoiceView is { } view && view.Parent is ContentControl holder ? Take(holder) : page.VoiceView;
            host.Show(); Settle(host);
            Picture(host, "voice-empty");
            page.ShowChatInVoice(Enumerable.Range(1, 12).Select(i => new SpinoHistoryEntry(DateTimeOffset.Now, i % 2 == 1, i % 2 == 1 ? $"افتح Chrome و دور على رقم {i}" : $"فتحت Chrome، ودي النتيجة رقم {i} من البحث.")).ToList());
            Settle(host);
            var scroll = page.VoiceView.GetVisualDescendants().OfType<FollowScrollView>().Single().Scroll;
            Assert.True(scroll.Viewport.Height > 250, $"{scroll.Viewport.Height}");
            void AtEnd() { Settle(host); Assert.True(scroll.ScrollBarMaximum.Y > 0); Assert.InRange(scroll.Offset.Y, scroll.ScrollBarMaximum.Y - 1, scroll.ScrollBarMaximum.Y + 1); }
            AtEnd();
            var words = "";
            foreach (var word in string.Join(' ', Enumerable.Repeat("عاوز أفتح GitHub وأشوف آخر commit", 12)).Split(' ')) { words += word + " "; page.VoiceHeard(words.Trim()); AtEnd(); }
            Picture(host, "voice-talking");
            words = "";
            foreach (var word in string.Join(' ', Enumerable.Repeat("تمام، بفتح Chrome دلوقتي", 12)).Split(' ')) { words += word + " "; page.VoiceAnswering(words.Trim()); AtEnd(); }
            host.Close();
        }
        finally { main.Close(); workspace.Shutdown(); }

        static object? Take(ContentControl holder) { var content = holder.Content; holder.Content = null; return content; }
    }

    [AvaloniaFact]
    public void Spinos_chat_keeps_the_answer_in_view_while_it_is_written()
    {
        var (page, main, workspace, _, _, _) = SpinoPageTests.OpenSpinoSide();
        try
        {
            main.Height = 560;
            for (var i = 0; i < 14; i++) page.AddBubble(new SpinoHistoryEntry(DateTimeOffset.Now, i % 2 == 0, "سطر رقم " + i));
            Settle(main);
            var scroll = main.GetVisualDescendants().OfType<FollowScrollView>().Single(view => view.IsEffectivelyVisible && view.GetVisualDescendants().OfType<Border>().Any(b => AutomationProperties.GetName(b)?.StartsWith("Spino: ") == true)).Scroll;
            var answer = "";
            for (var i = 0; i < 25; i++)
            {
                answer += "كلام جديد من Spino عن الموضوع ده. ";
                page.ShowLiveAnswer(answer); Settle(main);
                Assert.InRange(scroll.Offset.Y, scroll.ScrollBarMaximum.Y - 1, scroll.ScrollBarMaximum.Y + 1);
            }
            Assert.True(scroll.ScrollBarMaximum.Y > 0);
            Picture(main, "chat-answer");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public void The_floating_orb_shows_the_words_as_they_are_said()
    {
        var (conversation, _, _) = SpinoWindowTests.Loop(new SpinoWindowTests.FakeTools((_, _) => new { ok = true }));
        var window = new SpinoWindow(conversation, "Ctrl+Alt+Space");
        window.Show();
        void Say(string words)
        {
            ((Action<string>)typeof(SpinoConversation).GetField(nameof(SpinoConversation.Partial), BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(conversation)!)(words);
            Settle(window);
        }
        Say("افتح");
        Assert.Equal("افتح", window.CaptionText);
        Say("افتح GitHub");
        Assert.Equal("افتح GitHub", window.CaptionText);
        Assert.False(window.Expanded);
        Picture(window, "orb-talking");
        // In a long sentence the newest words are the ones that show.
        Say(string.Join(' ', Enumerable.Range(1, 80).Select(i => "كلمة" + i)));
        Assert.EndsWith("كلمة80", window.CaptionText);
        Assert.True(window.CaptionText.Length < 165);
        window.Close();
    }
}
