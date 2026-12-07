using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

/// <summary>One durable clarification step within the existing chat. Never resolves security approvals.</summary>
public sealed class InteractiveQuestionView : Border
{
    /// <summary>How long typing must pause before the custom answer is saved. Matches the composer's draft save.</summary>
    private static readonly TimeSpan DraftSaveDelay = TimeSpan.FromMilliseconds(800);

    public InteractiveQuestionView(Workspace workspace, PendingQuestion pending)
    {
        Name = "InteractiveQuestionCard";
        Classes.Add("card");
        Padding = new Thickness(20);
        this.Res(BorderBrushProperty, "WarningBrush");
        BorderThickness = new Thickness(2);
        InteractiveQuestions.Normalize(pending);
        var stepIndex = pending.CurrentIndex;
        bool Current() => ReferenceEquals(workspace.Question, pending) && pending.CurrentIndex == stepIndex;
        var question = pending.Questions[pending.CurrentIndex];
        var arabic = question.Prompt.Any(character => character is >= '\u0600' and <= '\u06ff');
        FlowDirection = arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        string Label(string english, string translated) => arabic ? translated : english;
        var body = Kit.Column(12,
            Kit.Text(Label($"{pending.From} needs your answer", $"{pending.From} يحتاج إجابتك"), "subtitle"),
            Kit.Text(Label($"Question {pending.CurrentIndex + 1} of {pending.Questions.Count}" + (question.Optional ? " · Optional" : ""), $"السؤال {pending.CurrentIndex + 1} من {pending.Questions.Count}" + (question.Optional ? " · اختياري" : "")), "caption"),
            Kit.Selectable(question.Prompt, "body"));
        var error = Kit.Text("", "small");
        error.IsVisible = false;
        var group = pending.Id + ":" + question.Id;
        var choices = new List<(ToggleButton Control, string? Id)>();
        var custom = new TextBox
        {
            Name = "QuestionCustomAnswer", Text = question.CustomAnswer, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 80, MaxLength = InteractiveQuestions.MaxAnswerLength, IsVisible = question.Other,
            PlaceholderText = Label("Write your answer…", "اكتب إجابتك…")
        };
        AutomationProperties.SetName(custom, Label("Your custom answer", "إجابتك الخاصة"));
        // Saving writes the whole session, so typed text is saved at most once per pause, as the composer's draft is.
        var draftTimer = new Avalonia.Threading.DispatcherTimer { Interval = DraftSaveDelay };
        void Save()
        {
            draftTimer.Stop();
            if (!Current()) return;
            workspace.SaveQuestionDraft(); error.Text = workspace.QuestionError; error.IsVisible = error.Text.Length > 0;
        }
        draftTimer.Tick += (_, _) => Save();
        // A pending typed answer is never lost when the card goes away before the pause ends.
        DetachedFromVisualTree += (_, _) => { if (draftTimer.IsEnabled) Save(); };
        void Select(ToggleButton source, string? id)
        {
            if (!Current() || pending.Completed) return;
            if (!question.MultiSelect && source.IsChecked == true)
                foreach (var choice in choices) if (!ReferenceEquals(choice.Control, source)) choice.Control.IsChecked = false;
            question.Selected = choices.Where(choice => choice.Id is not null && choice.Control.IsChecked == true).Select(choice => choice.Id!).ToList();
            question.Other = choices.Any(choice => choice.Id is null && choice.Control.IsChecked == true);
            question.Skipped = false;
            question.Answered = false;
            custom.IsVisible = question.Other;
            Save();
        }
        foreach (var option in question.Options)
        {
            var content = Kit.Column(3, Kit.Text(option.Label, "body"), option.Description.Length > 0 ? Kit.Text(option.Description, "caption") : null);
            ToggleButton control = question.MultiSelect ? new CheckBox { Content = content } : new RadioButton { GroupName = group, Content = content };
            control.IsChecked = question.Selected.Contains(option.Id);
            control.IsEnabled = !pending.Completed;
            AutomationProperties.SetName(control, option.Label);
            choices.Add((control, option.Id));
            control.IsCheckedChanged += (_, _) => Select(control, option.Id);
            body.Children.Add(control);
        }
        ToggleButton other = question.MultiSelect ? new CheckBox() : new RadioButton { GroupName = group };
        other.Content = Label("Other — Write my own answer", "أخرى — أكتب إجابتي");
        other.IsChecked = question.Other;
        other.IsEnabled = !pending.Completed;
        custom.IsEnabled = !pending.Completed;
        choices.Add((other, null));
        other.IsCheckedChanged += (_, _) => Select(other, null);
        AutomationProperties.SetName(other, Label("Other — Write my own answer", "أخرى — أكتب إجابتي"));
        body.Children.Add(other);
        body.Children.Add(custom);
        custom.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.TextProperty) return;
            if (!Current() || pending.Completed) return;
            question.CustomAnswer = custom.Text ?? "";
            question.Answered = false;
            draftTimer.Stop();
            draftTimer.Start();
        };
        body.Children.Add(error);
        var back = Kit.Button(Label("Back", "السابق"), () => { if (Current()) workspace.BackQuestion(); }, "subtle");
        back.IsEnabled = pending.CurrentIndex > 0 || pending.Completed;
        void Next()
        {
            if (!Current() || pending.Completed) return;
            draftTimer.Stop(); // NextQuestion saves the session itself.
            // TextChanged may still be queued when keyboard submission or an immediate click occurs.
            question.CustomAnswer = custom.Text ?? "";
            if (!workspace.NextQuestion()) { error.Text = workspace.QuestionError; error.IsVisible = true; }
        }
        var next = Kit.Button(Label(pending.CurrentIndex + 1 == pending.Questions.Count ? "Submit answers" : "Next", pending.CurrentIndex + 1 == pending.Questions.Count ? "إرسال الإجابات" : "التالي"), Next, "primary");
        var actions = Kit.Row(8, back, next);
        if (question.Optional)
            actions.Children.Add(Kit.Button(Label("Skip", "تخطي"), () => { question.Skipped = true; Next(); }, "subtle"));
        if (pending.Completed && !workspace.IsRunning)
        {
            actions.Children.Clear();
            actions.Children.Add(back);
            actions.Children.Add(Kit.Button(Label("Resume agent", "استئناف الوكيل"), async () =>
            {
                if (!await workspace.ResumeQuestionAsync()) { error.Text = Label("Could not resume. Check agent availability and permissions; answers remain saved.", "تعذر الاستئناف. تحقق من الوكيل والصلاحيات؛ الإجابات محفوظة."); error.IsVisible = true; }
            }, "primary"));
        }
        body.Children.Add(actions);
        body.Children.Add(Kit.Text(Label("Clarification only. Security permissions use separate approval cards.", "للتوضيح فقط. أذونات الأمان تستخدم بطاقات موافقة منفصلة."), "caption"));
        Child = body;
        KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter && args.KeyModifiers == KeyModifiers.Control && !pending.Completed) { Next(); args.Handled = true; }
        };
    }
}
