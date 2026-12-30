using System.Text.Json;

namespace Trex.Core.Spino;

/// <summary>A message Spino drafted and is waiting to send, shown to the person before they say yes.</summary>
public sealed record SpinoPendingMessage(string To, string Text);

/// <summary>What one thing the person said came to.</summary>
public sealed record SpinoTurn(bool Ok, string Reply, SpinoPendingMessage? Pending = null, bool Sent = false, bool AskedModel = false, string Handoff = "")
{
    /// <summary>True when the reply was already handed to the voice sentence by sentence while it streamed.</summary>
    public bool Spoken { get; init; }
    /// <summary>How long the parts took (the speech part is filled in by whoever heard it).</summary>
    public SpinoTimings Timings { get; init; } = new();
    /// <summary>What Spino did, in a few words each, for the chat.</summary>
    public IReadOnlyList<string> Actions { get; init; } = [];
    /// <summary>The same as the calls they were, for the model's memory of the talk.</summary>
    public IReadOnlyList<SpinoPastCall>? Calls { get; init; }

    /// <summary>True when the reply should be read in Arabic.</summary>
    public bool Arabic => SpinoEngine.IsArabic(Reply);
}

/// <summary>
/// Spino's brain: every request goes to the chosen model, which answers in its own words and acts through Spino's general tools.
/// Nothing is ready-made. A drafted message is sent only on the person's own yes.
/// </summary>
public sealed class SpinoEngine(ISpinoTools tools)
{

    /// <summary>
    /// The chosen model: it answers every request and acts through Spino's tools (see <see cref="SpinoModel"/> and SpinoBrains).
    /// </summary>
    public ISpinoThinker? Model { get; set; }

    /// <summary>Called with what each quick command did (its steps say where Spino's own cursor went), for the on-screen cursor.</summary>
    public Action<JsonElement>? Acted { get; set; }

    private SpinoPendingMessage? _pending;
    private DateTime _pendingAt;

    /// <summary>How long a drafted message waits for a yes; spino-tools forgets it after the same time.</summary>
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(2);

    /// <summary>Test seam: the clock.</summary>
    public Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    /// <summary>The message waiting for a yes, if any, and not older than <see cref="PendingLifetime"/>.</summary>
    public SpinoPendingMessage? Pending
    {
        get => _pending is not null && Now() - _pendingAt <= PendingLifetime ? _pending : null;
        private set { _pending = value; _pendingAt = Now(); }
    }

    private int _noted;

    /// <summary>Takes the drafted message out of a tool's result the moment it comes, whatever becomes of the request. False when there is none in it.</summary>
    public bool Drafted(JsonElement result)
    {
        if (DraftIn(result) is not { } draft) return false;
        Interlocked.Increment(ref _noted);
        Pending = draft;
        return true;
    }

    private static SpinoPendingMessage? DraftIn(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object) return null;
        if (result.TryGetProperty("needs_confirmation", out var confirm) && confirm.ValueKind == JsonValueKind.Object)
            return new SpinoPendingMessage(Text(confirm, "to"), Text(confirm, "text"));
        // Several steps handed back before the last one (the person spoke) may say it only in the step itself.
        return result.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array
            ? steps.EnumerateArray().Select(DraftIn).LastOrDefault(draft => draft is not null) : null;
    }

    public static bool IsArabic(string text) => text.Any(c => c is >= '\u0600' and <= '\u06FF');

    public Task<SpinoTurn> HandleAsync(string said, CancellationToken cancellationToken) => HandleAsync(said, cancellationToken, [], null);

    /// <summary>
    /// Handles what the person said. <paramref name="history"/> is the recent conversation for the model; <paramref name="speak"/>, when
    /// given, gets the model's reply sentence by sentence while it streams (the turn then says <see cref="SpinoTurn.Spoken"/>).
    /// </summary>
    public async Task<SpinoTurn> HandleAsync(string said, CancellationToken cancellationToken, IReadOnlyList<SpinoChatLine> history, Action<string>? speak)
    {
        said = (said ?? "").Trim();
        if (said.Length == 0) return new SpinoTurn(false, "");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // Nothing is ready-made: the chosen model reads every request and decides every word and every action.
        if (Model is not { } model)
            return new SpinoTurn(false, IsArabic(said)
                ? "مفيش موديل جاهز يرد. اختار موديل من الزرار اللي فوق."
                : "No model is ready to answer. Choose one with the button at the top.");
        return await AskFastModelAsync(model, said, "", history, speak, clock, cancellationToken).ConfigureAwait(false);
    }

    private async Task<SpinoTurn> AskFastModelAsync(ISpinoThinker model, string said, string ruleReply, IReadOnlyList<SpinoChatLine> history,
        Action<string>? speak, System.Diagnostics.Stopwatch clock, CancellationToken cancellationToken)
    {
        // What the rules already did (the first part of a longer sentence) is told to the model, which says it in its own words.
        var offset = clock.ElapsedMilliseconds;
        var message = ruleReply.Length > 0 ? said + "\n(Already done just now: " + ruleReply + ". Do only the rest.)" : said;
        var noted = Volatile.Read(ref _noted);
        var answer = await model.RunAsync(message, history, speak, cancellationToken).ConfigureAwait(false);
        // A drafted message waits for the person's own yes on its card. Where each result is taken as it comes (Drafted), that is done, and
        // the message may have been sent or dropped since.
        if (noted == Volatile.Read(ref _noted))
            foreach (var run in answer.Tools)
                if (DraftIn(run.Result) is { } draft) Pending = draft;
        var arabic = IsArabic(said);
        var reply = SpinoNotes.Without(answer.Reply);
        var ok = !answer.Failed && answer.Tools.All(run => !(run.Result.ValueKind == JsonValueKind.Object && run.Result.TryGetProperty("ok", out var flag) && flag.ValueKind == JsonValueKind.False));
        // The model couldn't answer at all: no words of its own exist, so the chat shows the reason (written, not said).
        if (answer.Failed && reply.Length == 0) reply = (arabic ? "الموديل مردّش: " : "The model didn't answer: ") + answer.Error;
        return new SpinoTurn(ok, reply, Pending, AskedModel: true, Handoff: answer.Handoff)
        {
            Spoken = speak is not null,
            Timings = new SpinoTimings(FirstWordMs: answer.FirstTokenMs < 0 ? -1 : offset + answer.FirstTokenMs,
                FirstActionMs: answer.FirstActionMs < 0 ? -1 : offset + answer.FirstActionMs, TotalMs: clock.ElapsedMilliseconds,
                Path: string.Join(" · ", new[] { model.Label, answer.Note, ToolProblem(answer.Tools) }.Where(part => part.Length > 0))),
            Actions = answer.Tools.Select(Describe).ToList(),
            Calls = SpinoNotes.CallsOf(answer.Tools),
        };
    }

    /// <summary>
    /// The real error of the first tool that failed ("open_app failed: …"), shown in the chat beside the timing, so what went wrong is
    /// plain whatever the model made of it.
    /// </summary>
    public static string ToolProblem(IReadOnlyList<SpinoToolRun> runs)
    {
        foreach (var run in runs)
            if (run.Result.ValueKind == JsonValueKind.Object && run.Result.TryGetProperty("ok", out var flag) && flag.ValueKind == JsonValueKind.False)
            {
                var error = run.Result.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
                if (error.Length > 160) error = error[..160] + "…";
                return run.Name + " failed" + (error.Length > 0 ? ": " + error : "");
            }
        return "";
    }

    /// <summary>A tool run in a few words, for the chat ("draw_shape: circle").</summary>
    public static string Describe(SpinoToolRun run)
    {
        var detail = run.Arguments.ValueKind == JsonValueKind.Object
            ? string.Join(", ", run.Arguments.EnumerateObject().Where(p => p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                .Select(p => p.Value.ToString()).Where(v => v.Length > 0).Take(3).Select(v => v.Length > 40 ? v[..40] + "…" : v))
            : "";
        var failed = run.Result.ValueKind == JsonValueKind.Object && run.Result.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False;
        return run.Name + (detail.Length > 0 ? ": " + detail : "") + (failed ? " ✗" : "");
    }

    /// <summary>Sends the waiting message. Call only on the person's own yes.</summary>
    /// <param name="words">False while a request runs: its model is busy, so nothing is said but the tools' own reason when it wasn't sent.</param>
    public async Task<SpinoTurn> ConfirmAsync(CancellationToken cancellationToken, bool words = true)
    {
        if (Pending is not { } pending) return new SpinoTurn(false, "مفيش رسالة مستنية.");
        // Exactly the message on the card: the tools send nothing when theirs is another one by now.
        var message = new { to = pending.To, text = pending.Text };
        JsonElement result;
        try { result = await tools.CallAsync("spino_confirm_send", message, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException) { return new SpinoTurn(false, "مبعتتش: مش قادر أوصل لأدوات Spino.", pending); }
        var sent = Bool(result, "sent");
        // One drafted meanwhile waits for its own yes.
        if (sent && ReferenceEquals(_pending, pending)) Pending = null;
        if (!words)
            return new SpinoTurn(sent, sent ? "" : Text(result, "error"), sent ? null : pending, Sent: sent)
            { Actions = [Describe(new SpinoToolRun("spino_confirm_send", JsonSerializer.SerializeToElement(message), result, 0))] };
        var reply = await WordsAsync("Send it to " + pending.To, result, cancellationToken).ConfigureAwait(false);
        return sent ? new SpinoTurn(true, reply, Sent: true) : new SpinoTurn(false, reply, pending);
    }

    /// <summary>The model's own words about something done (a confirmed send, a cancel); empty when no model can answer.</summary>
    private async Task<string> WordsAsync(string said, JsonElement result, CancellationToken cancellationToken)
    {
        if (Model is not { } model) return "";
        try { return await model.SayAsync(said, result.GetRawText(), [], cancellationToken).ConfigureAwait(false) ?? ""; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or TimeoutException or JsonException) { return ""; }
    }

    /// <summary>Drops the waiting message without sending it.</summary>
    /// <param name="words">False while a request runs: its model is busy, so nothing is said.</param>
    public async Task<SpinoTurn> CancelAsync(CancellationToken cancellationToken, bool words = true)
    {
        Pending = null;
        try { await tools.CallAsync("spino_cancel_send", new { }, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException) { }
        if (!words) return new SpinoTurn(true, "") { Actions = ["spino_cancel_send"] };
        return new SpinoTurn(true, await WordsAsync("Don't send it", System.Text.Json.JsonSerializer.SerializeToElement(new { ok = true, cancelled = true, sent = false }), cancellationToken).ConfigureAwait(false));
    }

    private static string Join(string first, string second) => first.Length == 0 ? second : first + "، " + second;

    private static string Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static bool Bool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static HashSet<string> Steps(JsonElement element)
    {
        var steps = new HashSet<string>(StringComparer.Ordinal);
        if (element.TryGetProperty("steps", out var array) && array.ValueKind == JsonValueKind.Array)
            foreach (var step in array.EnumerateArray())
                if (step.ValueKind == JsonValueKind.Object && step.TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.String)
                    steps.Add(action.GetString()!);
        return steps;
    }
}
