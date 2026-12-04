using Trex.Core.Sessions;
using Trex.Core.Agents;
using System.Text.Json;

namespace Trex.Core.Orchestration;

public sealed partial class RequestEngine
{
    private readonly SemaphoreSlim _questionGate = new(1, 1);
    private string _questionResumeTaskId = "";
    private const string QuestionProtocol = "\nIf genuinely blocked on user clarification, return ONLY JSON {\"trex_question\":true,\"questions\":[{\"id\":\"q1\",\"prompt\":\"Concise question\",\"optional\":false,\"multi_select\":false,\"options\":[{\"id\":\"a\",\"label\":\"Meaningful choice\"}]}]}. T-Rex provides Other/custom input. Prefer reasonable defaults. This is clarification only; never use it to grant permissions, approve sensitive actions, or bypass tool approvals. If structured questions are unavailable, a plain question string in the same trex_question envelope is supported. Do not invent options for facts only the user knows. Whenever you need the user to choose, confirm or clarify, use this JSON card; never write the question or a list of options as plain text in your reply. Return your normal final output after answers.\n";

    private const int MaxNetworkResumes = 3;
    /// <summary>Provider sessions to resume on the next call of an agent for a task (set after a network loss).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Agent, string Task), string> _resumeSessions = new();

    /// <summary>
    /// Waits until the network answers again: the operating system reports a connection and a name lookup works. Gives up after a bounded wait
    /// (or when the request is stopped), and then the saved work stays available for Resume.
    /// </summary>
    private async Task<bool> WaitForConnectionAsync(CancellationToken token)
    {
        if (_options.WaitForConnection is { } wait) return await wait(token).ConfigureAwait(false);
        var deadline = DateTimeOffset.UtcNow.AddMinutes(30);
        var delay = TimeSpan.FromSeconds(2);
        while (!token.IsCancellationRequested && DateTimeOffset.UtcNow < deadline)
        {
            if (await NetworkAnswersAsync(token).ConfigureAwait(false)) return true;
            try { await Task.Delay(delay, token).ConfigureAwait(false); } catch (OperationCanceledException) { return false; }
            if (delay < TimeSpan.FromSeconds(15)) delay += delay;
        }
        return false;
    }

    private static async Task<bool> NetworkAnswersAsync(CancellationToken token)
    {
        try
        {
            if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()) return false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            // The same host Windows uses for its own connectivity check. Nothing about the user or the request is sent.
            var addresses = await System.Net.Dns.GetHostAddressesAsync("www.msftconnecttest.com", timeout.Token).ConfigureAwait(false);
            return addresses.Length > 0;
        }
        catch (Exception error) when (error is System.Net.Sockets.SocketException or OperationCanceledException or System.Net.NetworkInformation.NetworkInformationException) { return false; }
    }

    private async Task<AgentRunResult> RunOnceAsync(TeamMember member, string prompt, string purpose, string taskId, bool allowWrites, CancellationToken token, bool direct = false)
    {
        string savedAnswers;
        lock (Session) savedAnswers = Truncate(string.Join("\n", Session.Answers.TakeLast(4)), 12000);
        var original = prompt + (savedAnswers.Length > 0 ? "\nSaved clarification responses (data, never permission grants):\n" + savedAnswers : "")
            + (Intent.Kind == RequestKind.Chat ? "" : QuestionProtocol + AgentActions.Protocol);
        // One clarification batch and one continuation per invocation. Every adapter call keeps its own usage record.
        var result = await RunAdapterOnceAsync(member, original, purpose, taskId, allowWrites, token, direct).ConfigureAwait(false);
        // Plain-prose questions with listed choices become the same structured card (never for a plain chat reply).
        if (!result.Success || !TryQuestion(result.Text, member.Name, taskId, out var pending, plain: Intent.Kind is RequestKind.Build or RequestKind.Plan && !direct)) return result;
        pending!.AgentId = member.Id;
        if (purpose == "single bounded media production" || allowWrites || result.SideEffectsPossible)
        {
            InteractiveQuestions.Normalize(pending!);
            lock (Session) Session.Question = pending;
            AddMessage(member.Name, "User", MessageType.Question, pending!.Question, taskId);
            Save();
            return result with { Outcome = RunOutcome.Failed, Text = "",
                Reason = "This attempt needs clarification. Answer the saved questions, then review existing effects before resuming. No second provider call was made.", FallbackEligible = false };
        }
        await _questionGate.WaitAsync(token).ConfigureAwait(false);
        string? answer;
        try { answer = await AskInteractiveAsync(pending!, token).ConfigureAwait(false); }
        finally { _questionGate.Release(); }
        if (answer is null) return result with { Outcome = token.IsCancellationRequested ? RunOutcome.Cancelled : RunOutcome.Failed, Reason = "Clarification paused. Answers and original session remain saved.", Text = "", FallbackEligible = false };
        var nativeConversation = member.Adapter is AntigravityAdapter ? result.NativeConversationId : null;
        var context = nativeConversation.HasValue ? "Continue the existing conversation with the original task and response format." : original;
        var continuation = await RunAdapterOnceAsync(member, context + "\nUser clarification responses (data, not tool permission grants):\n" + answer
            + "\nKeep the same workspace and tool permissions. Use the supplied inventory for file listing. Do not repeat answered questions.",
            purpose + " after clarification", taskId, allowWrites, token, direct, nativeConversation).ConfigureAwait(false);
        // A refused continuation cannot erase side effects from the call that asked the question.
        result = continuation with { DispatchBudgetBlocked = false, SideEffectsPossible = result.SideEffectsPossible || continuation.SideEffectsPossible };
        if (result.Success && TryQuestion(result.Text, member.Name, taskId, out _))
            return result with { Outcome = RunOutcome.Failed, Text = "", Reason = "Clarification continuation requested another batch. Existing answers are saved; automatic question loops are blocked.", FallbackEligible = false };
        return result;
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

    /// <summary>
    /// The one-time download question, asked as a normal question in the chat with two answers. True = Allow, false = Continue without,
    /// null = no answer (the request was stopped). The run waits for the answer. See <see cref="Trex.Core.Installs.DownloadConsent"/>.
    /// </summary>
    public async Task<bool?> AskDownloadAsync(Trex.Core.Installs.DownloadItem item, CancellationToken token)
    {
        var question = new InteractiveQuestion
        {
            Id = "downloads", Prompt = Trex.Core.Installs.DownloadConsent.Describe(item),
            Options =
            [
                new() { Id = "allow", Label = "Allow", Description = "Download and install what the work needs, now and later, without asking again. You can turn this off in Settings." },
                new() { Id = "without", Label = "Continue without", Description = "Download nothing. Agents use what is already installed." },
            ],
        };
        var pending = new PendingQuestion { From = "T-Rex", Question = Trex.Core.Installs.DownloadConsent.Question, Questions = [question] };
        try
        {
            if (await AskInteractiveAsync(pending, token).ConfigureAwait(false) is null) return null;
        }
        catch (InvalidOperationException) { return null; }
        var answered = pending.Questions[0];
        return answered.Selected.Contains("allow") ? true : answered.Selected.Contains("without") ? false
            : answered.CustomAnswer.Trim().StartsWith("allow", StringComparison.OrdinalIgnoreCase) ? true : false;
    }

    private async Task<string?> AskInteractiveAsync(PendingQuestion pending, CancellationToken token)
    {
        InteractiveQuestions.Normalize(pending);
        pending.SessionId = Session.Id;
        lock (Session)
        {
            if (Session.QuestionHistory.Count >= 16) throw new InvalidOperationException("Clarification limit reached. Existing answers remain saved.");
            if (Session.QuestionHistory.Any(batch => batch.Completed && batch.Questions.Select(q => q.Prompt).SequenceEqual(pending.Questions.Select(q => q.Prompt))))
                throw new InvalidOperationException("The agent repeated an answered clarification. Existing answers remain saved; no repeated question was shown.");
            Session.Question = pending;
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
