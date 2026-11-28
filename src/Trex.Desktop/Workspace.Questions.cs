using Trex.Core.Sessions;

namespace Trex.Desktop;

public sealed partial class Workspace
{
    public string QuestionError { get; private set; } = "";

    private async Task<string?> AwaitQuestionAsync(PendingQuestion question, CancellationToken token)
    {
        InteractiveQuestions.Normalize(question);
        // A background chat never shows its question inside another chat: its clarification pauses, saved with its own session.
        if (question.SessionId.Length > 0 && _parked.ContainsKey(question.SessionId)) return null;
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _answer = completion;
        using var registration = token.Register(() => completion.TrySetResult(null));
        App.Post(() =>
        {
            if (completion.Task.IsCompleted) return;
            Question = question;
            QuestionError = "";
            SessionChanged?.Invoke();
            if (Settings.Notifications.Enabled && Settings.Notifications.OnInputNeeded) Ui?.Notify($"{question.From} has a question", question.Question, ToastKind.Info, onlyWhenInactive: true);
        });
        try { return await completion.Task.ConfigureAwait(false); }
        finally { if (ReferenceEquals(_answer, completion)) _answer = null; }
    }

    public void SaveQuestionDraft()
    {
        if (Question is null || Session is null) return;
        lock (Session) Session.Question = Question;
        try { QuestionError = Core.Sessions.Save(Session) ? "" : "Your answer could not be saved. Check profile storage before continuing."; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { QuestionError = "Your answer could not be saved. Check profile storage before continuing."; ReportPersistenceFailure(error); }
    }

    public bool NextQuestion()
    {
        if (Question is not { } pending) return false;
        if (!InteractiveQuestions.MoveNext(pending, out var error)) { QuestionError = error; return false; }
        SaveQuestionDraft();
        if (QuestionError.Length > 0) return false;
        if (pending.Completed && _answer is { } completion)
        {
            completion.TrySetResult(InteractiveQuestions.Responses(pending));
            Question = null;
        }
        SessionChanged?.Invoke();
        return true;
    }

    public void BackQuestion()
    {
        if (Question is not { } pending) return;
        InteractiveQuestions.MoveBack(pending);
        SaveQuestionDraft();
        SessionChanged?.Invoke();
    }

    public Task<bool> ResumeQuestionAsync()
    {
        if (IsRunning || Session is not { Question.Completed: true } session) return Task.FromResult(false);
        // StartAsync rechecks all existing capability, privacy, write, and sensitive-action approvals.
        var agents = session.Runs.Select(run => run.AgentId).Append(session.Question.AgentId).Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return StartAsync(session.Request, agentIds: agents.Length > 0 ? agents : null, continueFrom: session, mode: Enum.TryParse<Trex.Core.Orchestration.ChatMode>(session.ChosenMode, true, out var mode) ? mode : Mode);
    }

    private void ResolveLegacyQuestion(string? text)
    {
        if (Question is not { } pending) { _answer?.TrySetResult(null); return; }
        if (string.IsNullOrWhiteSpace(text))
        {
            SaveQuestionDraft();
            _answer?.TrySetResult(null);
            SessionChanged?.Invoke();
            return;
        }
        InteractiveQuestions.Normalize(pending);
        var question = pending.Questions[pending.CurrentIndex];
        question.Selected.Clear(); question.Other = true; question.CustomAnswer = text.Trim(); question.Skipped = false;
        NextQuestion();
    }
}
