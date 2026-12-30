using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Sessions;

namespace Trex.Core.Orchestration;

public enum GoalStatus { Continue, Complete, Blocked, NeedsInput }

/// <summary>The plan is readable but asks for more tasks than the person allowed: their limit stands, so this is never repaired away.</summary>
public sealed class PlanBudgetException(string message) : PlanException(message);

public sealed class PlannedTask
{
    public string Id { get; set; } = "";
    public string OriginalId { get; set; } = "";
    public List<string> Aliases { get; set; } = [];
    public string Title { get; set; } = "";
    public string Objective { get; set; } = "";
    /// <summary>Agent id resolved from the leader's executor name.</summary>
    public string Agent { get; set; } = "";
    public List<string> Dependencies { get; set; } = [];
    public List<string> AffectedFiles { get; set; } = [];
    public List<string> RepairFor { get; set; } = [];
    public bool OptionalReview { get; set; }
    public string Phase { get; set; } = "";
    public string ExpectedOutput { get; set; } = "";
    /// <summary>Capability ids the planning model chose for this task, already validated. Empty when it chose none.</summary>
    public List<string> Capabilities { get; set; } = [];
    /// <summary>The model's stated reason for its capability choice.</summary>
    public string CapabilityReason { get; set; } = "";
    /// <summary>How hard the planning model says this task is. Null when it did not say; routing then falls back to its own estimate.</summary>
    public DifficultyTier? Difficulty { get; set; }
}

public sealed class LeaderPlan
{
    public GoalStatus Status { get; set; }
    /// <summary>The planner says it is done and names no check. The result is shown, and never called checked.</summary>
    public bool Unchecked { get; set; }
    /// <summary>Skills or tools the plan named that do not exist here, with the reason: left out, never replaced.</summary>
    public List<string> LeftOut { get; } = [];
    public string Reason { get; set; } = "";
    public string Verification { get; set; } = "";
    public string Question { get; set; } = "";
    public List<InteractiveQuestion> Questions { get; set; } = [];
    public List<PlannedTask> Tasks { get; set; } = [];
    /// <summary>Auto team mode: the team ids the planner chose after reading the request; null when the plan did not say.</summary>
    public List<string>? Teams { get; set; }
}

public class PlanException(string message) : Exception(message);

/// <summary>
/// Validates the leader's JSON plan and maps it onto canonical task ids.
/// Dependencies may refer to earlier tasks by id, title or alias; ambiguous,
/// unknown, self and cyclic references are rejected so the leader can repair
/// the plan once.
/// </summary>
public static partial class LeaderPlanParser
{
    [GeneratedRegex(@"^```(?:json)?\s*|\s*```$")]
    private static partial Regex Fence();

    [GeneratedRegex(@"[\s_\-]+")]
    private static partial Regex Separators();

    /// <summary>
    /// The first complete top-level JSON object in the reply. Models often wrap
    /// JSON in code fences or add a sentence before or after it.
    /// </summary>
    public static string ExtractJson(string text)
    {
        var trimmed = Fence().Replace(text.Trim(), "");
        var start = trimmed.IndexOf('{');
        if (start < 0) return trimmed;
        int depth = 0;
        bool quoted = false, escaped = false;
        for (var index = start; index < trimmed.Length; index++)
        {
            var ch = trimmed[index];
            if (quoted)
            {
                if (escaped) escaped = false;
                else if (ch == '\\') escaped = true;
                else if (ch == '"') quoted = false;
                continue;
            }
            if (ch == '"') quoted = true;
            else if (ch == '{') depth++;
            else if (ch == '}' && --depth == 0) return trimmed[start..(index + 1)];
        }
        return trimmed[start..];
    }

    private static string Alias(string reference) => Separators().Replace(reference.Trim().ToLowerInvariant(), "-").Trim('-');

    /// <param name="resolveAgent">Maps an executor name from the plan to an allowed agent id, or null.</param>
    /// <param name="candidates">When given, the capabilities each task chose are validated against it. A refused choice throws
    /// <see cref="CapabilitySelectionException"/> with the structured errors so the model can choose again; nothing is substituted.</param>
    /// <param name="lenient">
    /// Used after the planner had its chance to correct itself: what is still out of order is put in order or left out, so a mistake of form never
    /// ends a request. An unclear order between tasks becomes the order they are listed in. Only a reply with nothing usable in it still throws.
    /// </param>
    public static LeaderPlan Parse(string text, IReadOnlyList<TaskItem> existing, Func<string, string?> resolveAgent, CapabilityCandidateSet? candidates = null, bool lenient = false)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(ExtractJson(text), new JsonDocumentOptions { AllowTrailingCommas = true, MaxDepth = 32 });
            root = document.RootElement.Clone();
        }
        catch (JsonException ex) { throw new PlanException("The leader's reply is not valid JSON: " + ex.Message); }
        if (root.ValueKind != JsonValueKind.Object) throw new PlanException("The leader's reply is not a JSON object.");

        var plan = new LeaderPlan
        {
            Status = (Str(root, "goal_status") ?? "").Trim().Replace(' ', '_').Replace('-', '_').ToUpperInvariant() switch
            {
                "CONTINUE" => GoalStatus.Continue,
                "COMPLETE" => GoalStatus.Complete,
                "BLOCKED" => GoalStatus.Blocked,
                "NEEDS_INPUT" => GoalStatus.NeedsInput,
                // The content says what the missing word would have: questions wait for an answer, tasks are work to do.
                _ when Filled(root, "questions") || Str(root, "question") is { Length: > 0 } => GoalStatus.NeedsInput,
                _ when Filled(root, "tasks") => GoalStatus.Continue,
                _ when lenient && Str(root, "reason") is { Length: > 0 } => GoalStatus.Complete,
                var other => throw new PlanException($"Invalid goal_status '{other}'."),
            },
            Reason = Str(root, "reason") ?? "",
            Verification = Str(root, "verification") ?? "",
            Question = Str(root, "question") ?? "",
        };
        if (root.TryGetProperty("teams", out var teams) && teams.ValueKind == JsonValueKind.Array)
            plan.Teams = teams.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!.Trim())
                .Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        try { plan.Questions = InteractiveQuestions.Parse(root); }
        catch (ArgumentException error) { throw new PlanException(error.Message); }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddReference(string? reference, string canonical)
        {
            foreach (var key in new[] { reference, reference is null ? null : Alias(reference) })
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                if (references.TryGetValue(key, out var current) && current != canonical) ambiguous.Add(key);
                else references[key] = canonical;
            }
        }
        var next = 1;
        foreach (var task in existing)
        {
            if (string.IsNullOrWhiteSpace(task.Id) || !used.Add(task.Id)) throw new PlanException("Existing task list has a missing or duplicate id.");
            foreach (var reference in task.Aliases.Append(task.Id).Append(task.OriginalId).Append(task.Title).Append(task.Objective)) AddReference(reference, task.Id);
            if (Regex.Match(task.Id, @"^task-(\d+)$") is { Success: true } match) next = Math.Max(next, int.Parse(match.Groups[1].Value) + 1);
        }

        var rawTasks = root.TryGetProperty("tasks", out var tasksElement) && tasksElement.ValueKind == JsonValueKind.Array ? tasksElement.EnumerateArray().ToList() : [];
        if (lenient) rawTasks = rawTasks.Where(raw => (Str(raw, "objective") ?? Str(raw, "title") ?? "").Trim().Length > 0).ToList();
        foreach (var raw in rawTasks)
        {
            var objective = Str(raw, "objective") is { Length: > 0 } stated ? stated : Str(raw, "title") ?? "";
            var executor = Str(raw, "executor") ?? "";
            if (objective.Length == 0) throw new PlanException("A task has no objective.");
            var agent = resolveAgent(executor) ?? (lenient ? resolveAgent("auto") : null) ?? throw new PlanException($"Task executor '{executor}' is not an available agent.");
            var chosenCapabilities = Strings(raw, "capabilities").Select(value => value.Trim()).Where(value => value.Length > 0)
                // A planner that means "nothing" often writes the word instead of leaving the list empty.
                .Where(value => value.ToLowerInvariant() is not ("none" or "null" or "nothing" or "n/a" or "-") || candidates?.Validate([value]).Count == 0).ToList();
            // Left out, never replaced: a task may name no capability at all.
            if (lenient && candidates is not null)
                foreach (var value in chosenCapabilities.ToList())
                    if (candidates.Validate([value]) is { Count: > 0 } why)
                    {
                        chosenCapabilities.Remove(value);
                        plan.LeftOut.Add($"{value} ({why[0].Code})");
                    }
            if (candidates is not null && candidates.Validate(chosenCapabilities) is { Count: > 0 } refused)
                throw new CapabilitySelectionException(CapabilityCandidateSet.ErrorMessage(Str(raw, "title") ?? Str(raw, "id") ?? objective, refused));
            string id;
            do { id = $"task-{next++:d4}"; } while (!used.Add(id));
            var aliases = new[] { Str(raw, "id"), Str(raw, "title"), objective }.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!).Distinct().ToList();
            plan.Tasks.Add(new PlannedTask
            {
                Id = id, OriginalId = Str(raw, "id") ?? "", Aliases = aliases, Title = Str(raw, "title") ?? "", Objective = objective, Agent = agent,
                AffectedFiles = Strings(raw, "affected_files").Where(path => path.Length > 0).ToList(),
                Phase = (Str(raw, "phase") ?? "").Trim(), ExpectedOutput = (Str(raw, "expected_output") ?? "").Trim(),
                OptionalReview = raw.TryGetProperty("optional_review", out var optional) && optional.ValueKind == JsonValueKind.True,
                Capabilities = candidates is null ? [] : candidates.Canonical(chosenCapabilities).ToList(),
                CapabilityReason = (Str(raw, "capability_reason") ?? "").Trim(),
                Difficulty = ConfidenceTiers.Parse(Str(raw, "difficulty")),
            });
            AddReference(id, id);
            foreach (var alias in aliases) AddReference(alias, id);
        }

        for (var index = 0; index < rawTasks.Count; index++)
        {
            var task = plan.Tasks[index];
            string Resolve(string reference, string what)
            {
                if (string.IsNullOrWhiteSpace(reference)) throw new PlanException($"Empty {what} on {task.Id}.");
                if (ambiguous.Contains(reference) || ambiguous.Contains(Alias(reference))) throw new PlanException($"Ambiguous {what} '{reference}' on {task.Id}.");
                if (references.TryGetValue(reference, out var found) || references.TryGetValue(Alias(reference), out found)) return found;
                throw new PlanException($"Unknown {what} '{reference}' on {task.Id}.");
            }
            foreach (var reference in Strings(rawTasks[index], "dependencies"))
            {
                string dependency;
                try { dependency = Resolve(reference, "dependency"); }
                catch (PlanException) when (lenient)
                {
                    // Nobody can say which task was meant, so this one waits for all listed before it rather than starting too early.
                    foreach (var earlier in plan.Tasks.Take(index)) if (!task.Dependencies.Contains(earlier.Id)) task.Dependencies.Add(earlier.Id);
                    continue;
                }
                if (lenient && (dependency == task.Id || task.Dependencies.Contains(dependency))) continue;
                if (dependency == task.Id) throw new PlanException($"Task {task.Id} depends on itself.");
                if (task.Dependencies.Contains(dependency)) throw new PlanException($"Duplicate dependency '{reference}' on {task.Id}.");
                task.Dependencies.Add(dependency);
            }
            foreach (var reference in Strings(rawTasks[index], "repair_for"))
            {
                string target;
                try { target = Resolve(reference, "repair target"); }
                catch (PlanException) when (lenient) { continue; }
                if (!task.RepairFor.Contains(target)) task.RepairFor.Add(target);
            }
        }

        List<(string Id, IReadOnlyList<string> Dependencies)> Graph() => existing.Select(task => (task.Id, (IReadOnlyList<string>)task.Dependencies))
            .Concat(plan.Tasks.Select(task => (task.Id, (IReadOnlyList<string>)task.Dependencies))).ToList();
        if (lenient && FindCycle(Graph()) is not null)
            for (var index = 0; index < plan.Tasks.Count; index++)
            {
                plan.Tasks[index].Dependencies.Clear();
                if (index > 0) plan.Tasks[index].Dependencies.Add(plan.Tasks[index - 1].Id);
            }
        if (FindCycle(Graph()) is { } cycle) throw new PlanException("Dependency cycle: " + cycle);

        if (lenient)
        {
            if (plan.Status == GoalStatus.Complete && plan.Tasks.Count > 0) plan.Status = GoalStatus.Continue;
            if (plan.Status == GoalStatus.Continue && plan.Tasks.Count == 0 && plan.Reason.Length > 0) plan.Status = GoalStatus.Complete;
            if (plan.Status == GoalStatus.NeedsInput && plan.Question.Length == 0 && plan.Questions.Count == 0) plan.Question = plan.Reason;
            // Said as it is: nothing here claims a check that the reply does not mention.
            if (plan.Status == GoalStatus.Complete && plan.Verification.Length == 0) (plan.Unchecked, plan.Verification) = (true, "The planner did not say how this was checked.");
        }
        if (plan.Status == GoalStatus.Continue && !(lenient && plan.Tasks.Count > 0))
        {
            foreach (var failed in existing.Where(task => task.State is TaskState.Failed or TaskState.RepairRequired))
                if (!plan.Tasks.Any(task => task.RepairFor.Contains(failed.Id)))
                    throw new PlanException($"The plan has no repair task (repair_for) for failed task {failed.Id}.");
            if (plan.Tasks.Count == 0) throw new PlanException("CONTINUE needs at least one task.");
        }
        if (plan.Status == GoalStatus.Complete && (plan.Verification.Length == 0 || plan.Tasks.Count > 0))
            throw new PlanException("COMPLETE requires verification and no new tasks.");
        if (plan.Status == GoalStatus.NeedsInput && plan.Question.Length == 0 && plan.Questions.Count == 0)
            throw new PlanException("NEEDS_INPUT requires a question for the user.");
        return plan;
    }

    public static string? FindCycle(IReadOnlyList<(string Id, IReadOnlyList<string> Dependencies)> tasks)
    {
        var byId = tasks.GroupBy(task => task.Id).ToDictionary(group => group.Key, group => group.First().Dependencies);
        var marks = new Dictionary<string, int>();
        var path = new List<string>();
        string? Visit(string id)
        {
            marks[id] = 1;
            path.Add(id);
            foreach (var dependency in byId.GetValueOrDefault(id) ?? [])
            {
                if (marks.GetValueOrDefault(dependency) == 1)
                {
                    var start = path.IndexOf(dependency);
                    return string.Join(" -> ", path.Skip(start).Append(dependency));
                }
                if (marks.GetValueOrDefault(dependency) != 2 && Visit(dependency) is { } found) return found;
            }
            path.RemoveAt(path.Count - 1);
            marks[id] = 2;
            return null;
        }
        foreach (var (id, _) in tasks)
            if (marks.GetValueOrDefault(id) != 2 && Visit(id) is { } cycle) return cycle;
        return null;
    }

    private static bool Filled(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0;

    private static string? Str(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IEnumerable<string> Strings(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array) return [];
        return value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : item.ToString()).ToList();
    }
}

/// <summary>Executor replies: {"result": "...", "messages": [{"to","type","content"}]}.</summary>
public static partial class ExecutorReply
{
    public sealed record OperationalMessage(string To, string Type, string Content);

    public static readonly string[] MessageTypes = ["QUESTION", "ANSWER", "REQUEST", "RESULT", "BLOCKER", "HANDOFF", "REVIEW"];

    [GeneratedRegex("\"result\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex ResultField();

    /// <summary>The human-readable result, or the raw text when the reply is not the JSON contract.</summary>
    public static string ResultText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        try
        {
            using var document = JsonDocument.Parse(LeaderPlanParser.ExtractJson(text));
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String)
                return result.GetString() ?? "";
        }
        catch (JsonException) { }
        if (ResultField().Match(text) is { Success: true } match)
        {
            try { return JsonSerializer.Deserialize<string>("\"" + match.Groups[1].Value + "\"") ?? text.Trim(); }
            catch (JsonException) { }
        }
        return text.Trim();
    }

    /// <summary>Finds every top-level JSON object with a "messages" array in the reply.</summary>
    public static List<OperationalMessage> Messages(string text)
    {
        var list = new List<OperationalMessage>();
        int depth = 0, start = -1;
        bool quoted = false, escaped = false;
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            if (quoted)
            {
                if (escaped) escaped = false;
                else if (ch == '\\') escaped = true;
                else if (ch == '"') quoted = false;
                continue;
            }
            if (ch == '"') { quoted = true; continue; }
            if (ch == '{') { if (depth++ == 0) start = index; continue; }
            if (ch != '}' || depth == 0) continue;
            if (--depth != 0 || start < 0) continue;
            try
            {
                using var document = JsonDocument.Parse(text[start..(index + 1)]);
                if (document.RootElement.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array)
                    foreach (var message in messages.EnumerateArray())
                    {
                        if (message.ValueKind != JsonValueKind.Object) continue;
                        string Get(string name) => message.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
                        var type = Get("type").ToUpperInvariant();
                        if (Get("to").Length > 0 && Get("content").Length > 0 && MessageTypes.Contains(type))
                            list.Add(new OperationalMessage(Get("to"), type, Get("content")));
                    }
            }
            catch (JsonException) { }
            start = -1;
        }
        return list;
    }
}
