using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexInteractiveQuestionViewTests
{
    [AvaloniaFact]
    public void Three_inline_cards_keep_two_predefined_answers_and_one_custom_answer_during_reopen()
    {
        using var fixture = new QuestionFixture();
        var batch = fixture.Session.Question!;
        var card = new InteractiveQuestionView(fixture.Workspace, batch);
        card.GetVisualDescendants().OfType<RadioButton>().First().IsChecked = true;
        Click(card, "Next");
        Assert.Equal(1, batch.CurrentIndex);
        card = new(fixture.Workspace, batch);
        card.GetVisualDescendants().OfType<RadioButton>().First().IsChecked = true;
        Click(card, "Next");
        Assert.Equal(2, batch.CurrentIndex);
        var restored = fixture.Core.Sessions.Load(fixture.Session.Id)!;
        fixture.Workspace.ShowSession(restored);
        batch = restored.Question!;
        Assert.Equal(2, batch.CurrentIndex);
        card = new(fixture.Workspace, batch);
        card.GetVisualDescendants().OfType<RadioButton>().Last().IsChecked = true;
        card.GetVisualDescendants().OfType<TextBox>().Single().Text = "A lesson about lenses";
        Click(card, "Submit answers");
        Assert.True(batch.Completed);
        Assert.Equal(["a"], batch.Questions[0].Selected);
        Assert.Equal(["a"], batch.Questions[1].Selected);
        Assert.Equal("A lesson about lenses", batch.Questions[2].CustomAnswer);
        Assert.Contains(new InteractiveQuestionView(fixture.Workspace, batch).GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Resume agent");
        Assert.Empty(fixture.Workspace.PendingApprovals);
        Assert.False(fixture.Core.Settings.Permissions.DestructiveActions);
        Assert.False(fixture.Core.Settings.Permissions.ExternalCommunication);
        Assert.Equal(fixture.Session.Id, fixture.Workspace.Session!.Id);
    }

    [AvaloniaFact]
    public void Typing_a_custom_answer_saves_once_after_the_pause_not_once_per_character()
    {
        using var fixture = new QuestionFixture();
        var batch = fixture.Session.Question!;
        var card = new InteractiveQuestionView(fixture.Workspace, batch);
        var host = new Window { Width = 600, Height = 600, Content = card };
        host.Show();
        try
        {
            card.GetVisualDescendants().OfType<RadioButton>().Last().IsChecked = true;
            var box = card.GetVisualDescendants().OfType<TextBox>().Single();
            const string paragraph = "A placeholder answer typed one character at a time";
            for (var length = 1; length <= paragraph.Length; length++) box.Text = paragraph[..length];
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("", fixture.Core.Sessions.Load(fixture.Session.Id)!.Question!.Questions[0].CustomAnswer);
            host.Content = null;
            Assert.Equal(paragraph, fixture.Core.Sessions.Load(fixture.Session.Id)!.Question!.Questions[0].CustomAnswer);
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public async Task Cancellation_preserves_drafts_and_captured_completion_cannot_cancel_later_question()
    {
        using var fixture = new QuestionFixture();
        using var first = new CancellationTokenSource();
        var initial = fixture.Session.Question!;
        var waiting = fixture.Workspace.AskUserAsync(initial, first.Token);
        Dispatcher.UIThread.RunJobs();
        initial.Questions[0].Selected = ["b"];
        fixture.Workspace.SaveQuestionDraft();
        first.Cancel(); Assert.Null(await waiting);
        Assert.Equal(["b"], fixture.Core.Sessions.Load(fixture.Session.Id)!.Question!.Questions[0].Selected);
        using var second = new CancellationTokenSource();
        var later = fixture.Workspace.AskUserAsync(new() { Question = "Later question" }, second.Token);
        Dispatcher.UIThread.RunJobs();
        Assert.False(later.IsCompleted);
        second.Cancel(); Assert.Null(await later);
    }

    [AvaloniaFact]
    public void Required_validation_and_arabic_direction_use_standard_controls()
    {
        using var fixture = new QuestionFixture();
        var batch = fixture.Session.Question!;
        batch.Questions[0].Prompt = "اختر جمهور الدرس";
        var card = new InteractiveQuestionView(fixture.Workspace, batch);
        Assert.Equal(FlowDirection.RightToLeft, card.FlowDirection);
        Assert.Contains(card.GetVisualDescendants().OfType<RadioButton>(), button => button.Content?.ToString() == "أخرى — أكتب إجابتي");
        Assert.False(fixture.Workspace.NextQuestion());
        Assert.Equal(0, batch.CurrentIndex);
        Assert.NotEmpty(fixture.Workspace.QuestionError);
        Assert.All(card.GetVisualDescendants().OfType<RadioButton>(), button => Assert.True(button.Focusable));
    }

    private static void Click(Control card, string label)
    {
        var button = card.GetVisualDescendants().OfType<Button>().Single(item => AutomationProperties.GetName(item) == label);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private sealed class QuestionFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "trex-question-view-" + Guid.NewGuid().ToString("N"));
        public TrexCore Core { get; }
        public Workspace Workspace { get; }
        public Session Session { get; }
        public QuestionFixture()
        {
            var project = Path.Combine(Root, "project"); Directory.CreateDirectory(project);
            Core = new(PlatformFactory.Create(Path.Combine(Root, "home")));
            Core.Settings.EnabledAgents = []; Core.Settings.CheckForUpdates = false; Core.Settings.FirstRunComplete = true;
            Core.Settings.Permissions.DestructiveActions = false; Core.Settings.Permissions.ExternalCommunication = false;
            Workspace = new(Core, project);
            Session = new() { Project = project, Status = SessionStatus.Cancelled, Question = new() { From = "Test agent", Questions = Enumerable.Range(1, 3).Select(index => new InteractiveQuestion { Id = "q" + index, Prompt = "Choose " + index, Options = [new() { Id = "a", Label = "First" }, new() { Id = "b", Label = "Second" }] }).ToList() } };
            Core.Sessions.Save(Session); Workspace.ShowSession(Session);
        }
        public void Dispose() { Workspace.Shutdown(); Core.Stop(); }
    }
}
