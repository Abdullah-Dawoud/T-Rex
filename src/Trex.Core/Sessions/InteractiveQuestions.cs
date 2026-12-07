using System.Text.Json;

namespace Trex.Core.Sessions;

/// <summary>Clarification data only. These records never grant tool or security permissions.</summary>
public sealed class InteractiveQuestion
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Prompt { get; set; } = "";
    public List<QuestionOption> Options { get; set; } = [];
    public bool Optional { get; set; }
    public bool MultiSelect { get; set; }
    public List<string> Selected { get; set; } = [];
    public bool Other { get; set; }
    public string CustomAnswer { get; set; } = "";
    public bool Answered { get; set; }
    public bool Skipped { get; set; }
}

public sealed class QuestionOption
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Description { get; set; } = "";
}

public static class InteractiveQuestions
{
    public const int MaxQuestions = 8;
    public const int MaxAnswerLength = 4000;
    public static void Normalize(PendingQuestion pending)
    {
        if (pending.Questions.Count == 0) pending.Questions.Add(new() { Prompt = pending.Question });
        if (pending.Questions.Count > MaxQuestions) throw new ArgumentException("At most eight clarification questions are allowed.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var question in pending.Questions)
        {
            if (string.IsNullOrWhiteSpace(question.Prompt) || question.Prompt.Length > 2000 || !ids.Add(question.Id))
                throw new ArgumentException("Clarification questions need distinct identifiers and concise prompts.");
            if (question.Options.Count > 6 || question.Options.Any(option => string.IsNullOrWhiteSpace(option.Id) || string.IsNullOrWhiteSpace(option.Label) || option.Label.Length > 200 || option.Description.Length > 500)
                || question.Options.Select(option => option.Id).Distinct(StringComparer.Ordinal).Count() != question.Options.Count)
                throw new ArgumentException("Clarification choices must have distinct identifiers and concise labels.");
        }
        pending.CurrentIndex = Math.Clamp(pending.CurrentIndex, 0, pending.Questions.Count - 1);
        if (pending.Question.Length == 0) pending.Question = pending.Questions[0].Prompt;
    }

    public static string Validate(InteractiveQuestion question)
    {
        if (question.Skipped) return question.Optional ? "" : "This question requires an answer.";
        if (question.Selected.Distinct(StringComparer.Ordinal).Count() != question.Selected.Count || question.Selected.Any(id => !question.Options.Any(option => option.Id == id)))
            return "Choose an available option.";
        if (!question.MultiSelect && question.Selected.Count + (question.Other ? 1 : 0) > 1) return "Choose one answer.";
        if (question.CustomAnswer.Length > MaxAnswerLength) return "Keep your answer within 4,000 characters.";
        if (question.Other && string.IsNullOrWhiteSpace(question.CustomAnswer)) return "Write your own answer.";
        if (question.Selected.Count == 0 && !question.Other) return "Choose an answer or write your own.";
        return "";
    }

    public static bool MoveNext(PendingQuestion pending, out string error)
    {
        Normalize(pending);
        var current = pending.Questions[pending.CurrentIndex];
        error = Validate(current);
        if (error.Length > 0) return false;
        current.Answered = true;
        if (pending.CurrentIndex + 1 < pending.Questions.Count) pending.CurrentIndex++;
        else pending.Completed = pending.Questions.All(question => question.Answered && Validate(question).Length == 0);
        return true;
    }

    public static void MoveBack(PendingQuestion pending)
    {
        pending.Completed = false;
        pending.CurrentIndex = Math.Max(0, pending.CurrentIndex - 1);
    }

    public static string Responses(PendingQuestion pending) => JsonSerializer.Serialize(new
    {
        question_batch_id = pending.Id,
        answers = pending.Questions.Select(question => new
        {
            question_id = question.Id, question = question.Prompt, skipped = question.Skipped,
            selected = question.Selected.Select(id => new { id, label = question.Options.First(option => option.Id == id).Label }),
            custom_answer = question.Other ? question.CustomAnswer.Trim() : ""
        })
    });

    public static string DisplayResponses(PendingQuestion pending)
    {
        string Answer(InteractiveQuestion question) => question.Skipped ? "Skipped"
            : string.Join(", ", question.Selected.Select(id => question.Options.First(option => option.Id == id).Label)
                .Concat(question.Other ? [question.CustomAnswer.Trim()] : Array.Empty<string>()));
        return pending.Questions.Count == 1 ? Answer(pending.Questions[0])
            : string.Join("\n", pending.Questions.Select(question => question.Prompt + ": " + Answer(question)));
    }

    /// <summary>A bounded shared JSON protocol also works through text-only CLI adapters.</summary>
    public static List<InteractiveQuestion> Parse(JsonElement root)
    {
        if (!root.TryGetProperty("questions", out var items)) return [];
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() is < 1 or > MaxQuestions) throw new ArgumentException("questions must contain one to eight items.");
        var result = new List<InteractiveQuestion>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) throw new ArgumentException("Each clarification question must be an object.");
            string Text(JsonElement value, string name) => value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() ?? "" : "";
            bool Flag(string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
            var question = new InteractiveQuestion { Id = Text(item, "id"), Prompt = Text(item, "prompt"), Optional = Flag("optional"), MultiSelect = Flag("multi_select") };
            if (question.Id.Length == 0) question.Id = $"question-{result.Count + 1}";
            if (item.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array)
                foreach (var option in options.EnumerateArray())
                {
                    if (option.ValueKind != JsonValueKind.Object) throw new ArgumentException("Each clarification choice must be an object.");
                    question.Options.Add(new() { Id = Text(option, "id"), Label = Text(option, "label"), Description = Text(option, "description") });
                }
            // Like a question id, a missing choice id is made up here, distinct from the ids the model did give.
            var next = 1;
            foreach (var option in question.Options.Where(option => option.Id.Length == 0))
            {
                while (question.Options.Any(other => other.Id == $"option-{next}")) next++;
                option.Id = $"option-{next++}";
            }
            result.Add(question);
        }
        Normalize(new() { Questions = result });
        return result;
    }
}
