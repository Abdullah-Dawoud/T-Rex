using Trex.Core.Sessions;

namespace Trex.Desktop;

public sealed partial class Workspace
{
    /// <summary>
    /// Changes an earlier message in place: the chat goes back to that point, everything after it goes, and the agent continues from the new
    /// words. It stays the same chat, with its name, agents, models, skills, access, folder and place in the list, also when the first message
    /// is the one that changed. Returns false when nothing was changed or the message could not be sent; the caller keeps the words then.
    /// </summary>
    internal async Task<bool> EditMessageAsync(Session turn, string text)
    {
        if (IsRunning)
        {
            Cancel();
            for (var waited = 0; IsRunning && waited < 150; waited++) await Task.Delay(100).ConfigureAwait(true);
            if (IsRunning) { Ui?.Toast("Still stopping", "Your new text is kept. Send it again in a moment.", ToastKind.Info); return false; }
        }
        if (ConversationRewind.Split(ConversationTurns(), turn.Id, keepTarget: false) is not { } split || split.Removed.Count == 0) return false;
        var first = split.Kept.Count == 0;
        var keptAccess = FullAccessActive;
        var skills = SkillOverrides.ToArray();
        var waiting = PendingAttachments.ToArray();
        var files = await new EditedFilesRewind(Core.Git, Core.Platform.Paths.DataRoot).RunAsync(split.Removed).ConfigureAwait(true);
        var (ok, continueFrom) = await RewindAsync(turn.Id, keepTarget: false, restoreFiles: false, quiet: true).ConfigureAwait(true);
        if (!ok) return false;
        if (first)
        {
            // The chat has no turn left for a moment. What belongs to it is put back before its new first turn starts.
            foreach (var (id, on) in skills) SkillOverrides[id] = on;
            ChatAgents = turn.AgentIds is { Count: > 0 } ids ? new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase) : null;
            ChatModels.Clear();
            foreach (var (id, model) in turn.AgentModels ?? new Dictionary<string, string>()) ChatModels[id] = model;
            if (keptAccess) _fullAccessProject = Project?.Path ?? ChatKey;
        }
        PendingAttachments.Clear();
        foreach (var item in turn.InputAttachments.Where(item => File.Exists(item.Path))) PendingAttachments.Add(item.Path);
        var started = await StartAsync(text, continueFrom: continueFrom, sameChatAs: turn).ConfigureAwait(true);
        PendingAttachments.Clear();
        foreach (var path in waiting) PendingAttachments.Add(path);
        if (started && Session is { } now)
        {
            if (first && turn.Title.Length > 0 && turn.Title != SessionStore.MakeTitle(turn.Request)) now.Title = turn.Title;
            if (first) MoveThreads(turn.Id, now.Id);
            MovePins(split.Removed.Select(item => item.Id), now.Id);
        }
        TellAboutFiles(files);
        return started;
    }

    private void TellAboutFiles(EditedFiles files)
    {
        if (files.Count == 0 && !files.Left) return;
        var words = files.Count > 0
            ? $"{files.Count} file{(files.Count == 1 ? "" : "s")} went back to how {(files.Count == 1 ? "it was" : "they were")} before this message." + (files.Left ? " Some others could not and stay as they are." : "")
            : "The files stay as they are: this folder has no saved point to go back to.";
        if (files.BringBack is not { } back) { Ui?.Toast("Message changed", words, ToastKind.Info); return; }
        Ui?.Toast("Message changed", words, ToastKind.Info, "Bring the files back", async () =>
        {
            var ok = await back().ConfigureAwait(true);
            Ui?.Toast(ok ? "The files are back" : "Not every file came back", ok ? "They are as they were before you changed the message." : "Files made since then were left alone.", ok ? ToastKind.Success : ToastKind.Error);
        });
    }

    /// <summary>Side threads belong to the first turn of their chat, so they follow it.</summary>
    private void MoveThreads(string from, string to)
    {
        foreach (var item in Core.Sessions.List().Where(item => item.ParentSessionId == from))
            if (Core.Sessions.Load(item.Id) is { } thread) { thread.ParentSessionId = to; Core.Sessions.Save(thread); }
    }

    internal const string PinnedChatsKey = "pinned_sessions";

    /// <summary>A pinned chat stays pinned when the turn that carried the pin is replaced.</summary>
    private void MovePins(IEnumerable<string> from, string to)
    {
        if (Settings.AdditionalData?.TryGetValue(PinnedChatsKey, out var value) != true || value.ValueKind != System.Text.Json.JsonValueKind.Array) return;
        var pinned = value.EnumerateArray().Select(item => item.ValueKind == System.Text.Json.JsonValueKind.String ? item.GetString() ?? "" : "").Where(id => id.Length > 0).ToList();
        if (pinned.RemoveAll(from.ToHashSet(StringComparer.Ordinal).Contains) == 0) return;
        pinned.Add(to);
        Settings.AdditionalData[PinnedChatsKey] = System.Text.Json.JsonSerializer.SerializeToElement(pinned.ToArray());
        SaveSettings();
    }
}
