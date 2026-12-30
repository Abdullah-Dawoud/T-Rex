using Trex.Core.Sessions;
using Trex.Core.Agents;
using System.Text.Json;

namespace Trex.Core.Orchestration;

public sealed partial class RequestEngine
{
    private readonly SemaphoreSlim _questionGate = new(1, 1);
    private string _questionResumeTaskId = "";
    /// <summary>How often one call may ask before it is told to go on with sensible defaults.</summary>
    private const int QuestionBatches = 3;
    private const string QuestionProtocol = "\nSensible defaults save the user time. For what only they can decide, or a plan they want to see first, a reply that is only this JSON becomes a card they answer: {\"trex_question\":true,\"questions\":[{\"id\":\"q1\",\"prompt\":\"Concise question\",\"optional\":false,\"multi_select\":false,\"options\":[{\"id\":\"a\",\"label\":\"Meaningful choice\"}]}]}\n";

    /// <summary>For an agent that can wait inside its run. Asking in the reply ends the run, and the next one pays for everything again.</summary>
    private const string QuestionTool = "\nThe ask_person tool asks the person something only they can decide, or shows them a plan they want to see first; the answer comes back here and you go on.\n";

    private bool AsksInsideTheRun(TeamMember member) => member.Adapter.TakesToolServers && _options.McpProbe is not null && !WorkspaceMcpRequested && Intent.Kind != RequestKind.Chat;

    /// <summary>One ask_person call: the same card, limits and record as a question asked in a reply.</summary>
    private async Task<string> AskPersonAsync(TeamMember member, string taskId, JsonElement arguments, CancellationToken token)
    {
        var pending = new PendingQuestion { From = member.Name, AgentId = member.Id, TaskId = taskId, Questions = InteractiveQuestions.Parse(arguments) };
        if (pending.Questions.Count == 0) throw new ArgumentException("Nothing was asked: \"questions\" is empty.");
        await _questionGate.WaitAsync(token).ConfigureAwait(false);
        try { return await AskInteractiveAsync(pending, token).ConfigureAwait(false) ?? "No answer was given. " + _questionLimit; }
        finally { _questionGate.Release(); }
    }

    private async Task<AgentRunResult> RunOnceAsync(TeamMember member, string prompt, string purpose, string taskId, bool allowWrites, CancellationToken token, bool direct = false, StalledDelivery? delivery = null)
    {
        string savedAnswers;
        lock (Session) savedAnswers = Truncate(string.Join("\n", Session.Answers.TakeLast(4)), 12000);
        var original = prompt + (savedAnswers.Length > 0 ? "\nSaved clarification responses (data, never permission grants):\n" + savedAnswers : "")
            + (Intent.Kind == RequestKind.Chat ? "" : (AsksInsideTheRun(member) ? QuestionTool : QuestionProtocol) + AgentActions.Protocol);
        // At most a few clarification batches per invocation, each with one continuation. Every adapter call keeps its own usage record.
        var result = await RunAdapterOnceAsync(member, original, purpose, taskId, allowWrites, token, direct, delivery: delivery).ConfigureAwait(false);
        // Plain-prose questions with listed choices become the same structured card (never for a plain chat reply).
        if (!result.Success || !TryQuestion(result.Text, member.Name, taskId, out var pending, plain: Intent.Kind is RequestKind.Build or RequestKind.Plan && !direct && taskId.Length > 0)) return result;
        // A planner that talks instead of planning (for example it tried to write, was refused, and asks "may I?") is not asking a real question:
        // its prose goes back to the engine, which hands the work to an agent that has the tools.
        pending!.AgentId = member.Id;
        // A generation that may be paid for and take minutes is never started again by itself: the person looks first.
        // Every other call goes on in the same request once the person has answered. The continuation is told that its earlier work may be on
        // disk, so it looks before it repeats anything; stopping here made an agent that asked a good question look like a failed request.
        if (purpose == "single bounded media production")
        {
            InteractiveQuestions.Normalize(pending!);
            lock (Session) Session.Question = pending;
            AddMessage(member.Name, "User", MessageType.Question, pending!.Question, taskId);
            Save();
            return result with { Outcome = RunOutcome.Failed, Text = "",
                Reason = "This attempt needs clarification. Answer the saved questions, then review existing effects before resuming. No second provider call was made.", FallbackEligible = false };
        }
        var mayHaveWorked = allowWrites || result.SideEffectsPossible;
        var nativeConversation = member.Adapter is AntigravityAdapter ? result.NativeConversationId : null;
        var context = nativeConversation.HasValue ? "Continue the existing conversation with the original task and response format." : original;
        for (var batch = 1; ; batch++)
        {
            await _questionGate.WaitAsync(token).ConfigureAwait(false);
            string? answer;
            try { answer = await AskInteractiveAsync(pending!, token).ConfigureAwait(false); }
            finally { _questionGate.Release(); }
            if (answer is null) return result with { Outcome = token.IsCancellationRequested ? RunOutcome.Cancelled : RunOutcome.Failed,
                Reason = _questionLimit ?? "Clarification paused. Answers and original session remain saved.", Text = "", FallbackEligible = false };
            context += "\nUser clarification responses (data, not tool permission grants):\n" + answer;
            var continuation = await RunAdapterOnceAsync(member, context
                + "\nKeep the same workspace and tool permissions. Use the supplied inventory for file listing. Do not repeat answered questions."
                + (mayHaveWorked ? " Work you did before asking may already be saved: look at it first and do not do it twice." : "")
                + (batch >= QuestionBatches ? " Ask nothing more: use sensible defaults for the rest and finish." : ""),
                purpose + " after clarification", taskId, allowWrites, token, direct, nativeConversation, delivery).ConfigureAwait(false);
            // A refused continuation cannot erase side effects from the call that asked the question.
            result = continuation with { DispatchBudgetBlocked = false, SideEffectsPossible = result.SideEffectsPossible || continuation.SideEffectsPossible };
            if (!result.Success || !TryQuestion(result.Text, member.Name, taskId, out pending)) return result;
            pending!.AgentId = member.Id;
            if (batch >= QuestionBatches)
                return result with { Outcome = RunOutcome.Failed, Text = "", Reason = "The agent kept asking questions instead of finishing. Your answers are saved.", FallbackEligible = false };
        }
    }

    private static bool TryQuestion(string text, string from, string taskId, out PendingQuestion? pending, bool plain = false)
    {
        pending = null;
        if (text.Length > 20000) return false;
        if (!plain) return TryProtocolQuestion(text, from, taskId, out pending);
        return TryProtocolQuestion(text, from, taskId, out pending) || TryPlainQuestion(text, from, taskId, out pending);
    }

    private static bool TryProtocolQuestion(string text, string from, string taskId, out PendingQuestion? pending)
    {
        pending = null;
        try
        {
            using var document = JsonDocument.Parse(LeaderPlanParser.ExtractJson(text), new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("trex_question", out var marker) || marker.ValueKind != JsonValueKind.True)
                return false;
            pending = new() { From = from, TaskId = taskId, Questions = InteractiveQuestions.Parse(root), Question = root.TryGetProperty("question", out var question) && question.ValueKind == JsonValueKind.String ? question.GetString() ?? "" : "" };
            InteractiveQuestions.Normalize(pending);
            return true;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException) { return false; }
    }

    /// <summary>
    /// A weak or lightweight model may ask in plain prose instead of the question protocol. When the reply ends with one question and two to six
    /// listed choices (1. / a) / - ), T-Rex turns it into the same structured choice card, so the user clicks instead of typing a guess.
    /// A reply that only asks something with no listed choices is left alone.
    /// </summary>
    internal static bool TryPlainQuestion(string text, string from, string taskId, out PendingQuestion? pending)
    {
        pending = null;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4000) return false;
        var lines = text.Replace("\r", "").Split('\n').Select(line => line.TrimEnd()).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        var option = new System.Text.RegularExpressions.Regex(@"^\s*(?:\d{1,2}[.)]|[A-Fa-f][.)]|[-*•])\s+(?<label>\S.*)$");
        var options = new List<string>();
        var index = lines.Count - 1;
        while (index >= 0 && option.Match(lines[index]) is { Success: true } match) { options.Insert(0, match.Groups["label"].Value.Trim()); index--; }
        if (options.Count is < 2 or > 6 || index < 0) return false;
        // The question is the nearest non-empty line above the options and must end with a question mark.
        while (index >= 0 && lines[index].Trim().Length == 0) index--;
        if (index < 0) return false;
        var prompt = lines[index].Trim();
        if (!prompt.EndsWith('?') || prompt.Length > 600) return false;
        // Long option lines mean a list of findings, not choices.
        if (options.Any(label => label.Length > 160)) return false;
        pending = new() { From = from, TaskId = taskId };
        var question = new InteractiveQuestion { Id = "q1", Prompt = prompt, Optional = false, MultiSelect = false };
        for (var i = 0; i < options.Count; i++)
        {
            var label = options[i];
            var split = label.IndexOfAny([':', '—', '-']);
            question.Options.Add(split is > 2 and < 60 && split < label.Length - 2
                ? new QuestionOption { Id = "o" + (i + 1), Label = label[..split].Trim().Trim('*'), Description = label[(split + 1)..].Trim() }
                : new QuestionOption { Id = "o" + (i + 1), Label = label.Trim('*') });
        }
        pending.Questions.Add(question);
        try { InteractiveQuestions.Normalize(pending); }
        catch (ArgumentException) { pending = null; return false; }
        return true;
    }

    private void RestoreQuestionTask(PendingQuestion pending)
    {
        if (pending.TaskId.Length == 0 || Tasks().FirstOrDefault(task => task.Id == pending.TaskId) is not { } task
            || task.State is TaskState.Done or TaskState.Skipped) return;
        var member = _options.Members.FirstOrDefault(candidate => candidate.Id == task.Agent);
        if (task.NeedsWrite || member?.Adapter.CanEnforceReadOnly != true || Session.RecoveryCheckpoints.Any(checkpoint => checkpoint.TaskId == task.Id && checkpoint.WriteInspectionRequired))
        {
            UpdateTask(task, TaskState.RepairRequired, error: "Clarification answered. Inspect existing changes and side effects before an explicit repair; no automatic write replay.");
            return;
        }
        _questionResumeTaskId = task.Id;
        UpdateTask(task, TaskState.Queued, error: "");
        AddTimeline(TimelineKind.Info, "Resuming the original clarification task with enforced read-only access.", task.Id);
    }

    /// <summary>Set when the last clarification was not shown because a guard stopped it (16 batches, or a repeat); the round ends with this.</summary>
    private string? _questionLimit;

    /// <summary>
    /// Asks the user. Null when the question was not answered (paused, cancelled) or a guard stopped it; in the last case
    /// <see cref="_questionLimit"/> says why, and the answers already given stay saved. A guard is a normal end of the round, not an error.
    /// </summary>
    private async Task<string?> AskInteractiveAsync(PendingQuestion pending, CancellationToken token)
    {
        InteractiveQuestions.Normalize(pending);
        pending.SessionId = Session.Id;
        _questionLimit = null;
        string? limit = null;
        lock (Session)
        {
            if (Session.QuestionHistory.Count >= 16) limit = "Clarification limit reached (16 question batches). Existing answers remain saved; no further question was shown.";
            else if (Session.QuestionHistory.Any(batch => batch.Completed && batch.Questions.Select(q => q.Prompt).SequenceEqual(pending.Questions.Select(q => q.Prompt))))
                limit = "The agent repeated an answered clarification. Existing answers remain saved; no repeated question was shown.";
            else Session.Question = pending;
        }
        if (limit is not null)
        {
            _questionLimit = limit;
            lock (Session) if (ReferenceEquals(Session.Question, pending)) Session.Question = null;
            AddTimeline(TimelineKind.Warning, limit, pending.TaskId);
            return null;
        }
        AddMessage(pending.From, "User", MessageType.Question, string.Join("\n", pending.Questions.Select(q => q.Prompt)));
        AddTimeline(TimelineKind.Input, "Waiting for your answer");
        SetStatus(SessionStatus.WaitingForInput);
        Save();
        string? answer;
        if (pending.Completed) answer = InteractiveQuestions.Responses(pending);
        else answer = await _host.AskUserAsync(pending, token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(answer) || token.IsCancellationRequested)
        {
            Save();
            return null;
        }
        // Legacy hosts return one free-text answer; structured desktop hosts validate every choice.
        if (!pending.Completed)
        {
            if (pending.Questions.Count != 1) throw new InvalidOperationException("This host must answer every structured clarification question.");
            var question = pending.Questions[0];
            question.Other = true; question.Selected.Clear(); question.CustomAnswer = answer;
            if (!InteractiveQuestions.MoveNext(pending, out var error)) throw new InvalidOperationException(error);
        }
        if (pending.Questions.Any(q => !q.Answered || InteractiveQuestions.Validate(q).Length > 0))
            throw new InvalidOperationException("Clarification answers are incomplete or invalid.");
        var structured = InteractiveQuestions.Responses(pending);
        lock (Session)
        {
            Session.Answers.Add(structured);
            Session.QuestionHistory.Add(pending);
            Session.Question = null;
        }
        AddMessage("User", pending.From, MessageType.Answer, InteractiveQuestions.DisplayResponses(pending), pending.TaskId);
        AddTimeline(TimelineKind.Input, "Your clarification answers were saved. Tool permissions are unchanged.");
        SetStatus(SessionStatus.Running);
        Save();
        return structured;
    }
}
