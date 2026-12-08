using Trex.Core.Memory;
using Trex.Core.Runtime;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace Trex.Desktop.Pages;

/// <summary>Selected-file preview and explicit project assignment. Never searches local AI histories.</summary>
public sealed partial class MemoryImportWizard(MainWindow window, MemoryProject destination)
{
    private MemoryStore Store => window.Workspace.Core.Memory;
    public async Task ChooseAsync()
    {
        var source = new ComboBox { ItemsSource = new[] { "ChatGPT", "Codex", "OpenCode", "T-Rex (including older exports)", "Claude", "Gemini", "Other" }, SelectedIndex = 0 };
        AutomationProperties.SetName(source, "Import from");
        var guide = Kit.Text("Select conversations.json from your ChatGPT data export.", "body");
        guide.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        source.SelectionChanged += (_, _) => guide.Text = source.SelectedIndex switch
        {
            0 => "Select conversations.json from your ChatGPT data export.",
            1 => "Select a Codex rollout JSONL file you own. Compacted or rolled-back sessions are not supported.",
            2 => "Select an OpenCode session JSON export. Reverted sessions are not supported.",
            3 => "Select a T-Rex or T-Rex project session JSON export.",
            4 => "Select Claude conversations.json (verified text subset). Uploaded files and tool events are omitted.",
            5 => "Select a legacy Gemini CLI session JSON or Gemini Apps Takeout My Activity JSON. New JSONL schemas are not guessed.",
            _ => "This provider has no verified importer yet. Supported exports are detected from their contents. Renaming a file does not convert it."
        };
        if (await window.Dialogs.ShowAsync("Import AI History", Kit.Column(12, source, guide,
            Kit.Text("T-Rex reads only the file you choose. Preview comes before import; nothing is sent to an AI.", "small")), ["Choose export", "Cancel"]) != 0) return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose AI history export", AllowMultiple = false });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } file) await ReviewAsync(file);
    }

    public async Task<bool> ReviewAsync(string file, string? archiveEntry = null)
    {
        if (Path.GetExtension(file).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var entries = await Task.Run(() => MemoryExportArchive.List(file));
            if (archiveEntry is null && entries.Count == 1) archiveEntry = entries[0].Name;
            if (archiveEntry is null)
            {
                var choice = new ComboBox { ItemsSource = entries.Select(entry => entry.Name).ToArray(), SelectedIndex = 0 };
                if (await window.Dialogs.ShowAsync("Choose AI history from the export", Kit.Column(8, Kit.Text("Only supported JSON is read. Attachments, scripts and unrelated account data are not extracted.", "body"), choice), ["Preview selected entry", "Cancel"]) != 0) return false;
                archiveEntry = entries[choice.SelectedIndex].Name;
            }
            return await ReviewStreamingAsync(file, archiveEntry);
        }
        if (await IsArrayAsync(file)) return await ReviewStreamingAsync(file, null);
        using var cancellation = new CancellationTokenSource();
        var loading = Kit.Text("Reading selected export…", "body");
        var previewTask = MemoryImportReview.PreviewAsync(file, Store, cancellation.Token);
        // File parsing is bounded and runs off the UI thread; cancellation never imports anything.
        var wait = window.Dialogs.ShowAsync("Preview AI history", Kit.Column(8, loading, new ProgressBar { IsIndeterminate = true, Height = 4 }), ["Cancel"]);
        var completed = await Task.WhenAny(previewTask, wait);
        if (completed == wait) { cancellation.Cancel(); try { await previewTask; } catch (OperationCanceledException) { } return false; }
        window.Dialogs.Close(-1); await wait;
        var preview = await previewTask;
        var projects = Store.Projects().ToDictionary(p => p.Id);
        var suggested = preview.Conversations.Count(i => i.SuggestedProject == destination.Id);
        var unresolved = preview.Conversations.Count(i => i.SuggestedProject is null);
        var assignment = new ComboBox { ItemsSource = new[] { "Only exact matches for " + destination.Name, "All conversations to " + destination.Name }, SelectedIndex = 0 };
        AutomationProperties.SetName(assignment, "Import assignment");
        var rows = Kit.Column(6, Kit.Text($"Detected: {preview.Provider} · {preview.Conversations.Count} conversations", "subtitle"),
            Kit.Text($"Destination: {destination.Name}", "body"), Kit.Text($"Exact project matches: {suggested} · Unassigned: {unresolved}", "small"));
        foreach (var group in preview.Conversations.Where(i => i.SuggestedProject is not null).GroupBy(i => i.SuggestedProject!))
            rows.Children.Add(Kit.Text($"Suggested: {projects.GetValueOrDefault(group.Key)?.Name ?? "Unknown project"} · {group.Count()}", "small"));
        rows.Children.Add(assignment);
        var retainRaw = new CheckBox { Content = "Keep the raw text from this file (it may include tool output or personal data)", IsChecked = false };
        var register = new CheckBox { Content = "Keep this file as a source you chose yourself", IsChecked = true };
        rows.Children.Add(retainRaw); rows.Children.Add(register);
        rows.Children.Add(Kit.Text("A conversation is suggested for a project only when it names that project's exact folder path. Anything less certain stays out of memory unless you assign all of it to this project. Imported text is not checked, so it stays marked as unverified.", "small"));
        foreach (var item in preview.Conversations.Take(8)) rows.Children.Add(Kit.Text("• " + Redactor.Redact(item.Conversation.Title), "caption"));
        if (await window.Dialogs.ShowAsync("Review what was found", new ScrollViewer { Content = rows, MaxHeight = 420 }, ["Import selected", "Cancel"]) != 0) return false;
        var onlySuggested = assignment.SelectedIndex == 0;
        if (onlySuggested && suggested == 0) { await window.Dialogs.MessageAsync("Nothing was imported", "No conversation in this export names this project's exact folder, so none was assigned and nothing was imported. If the export belongs here, choose it again and assign all of it to this project."); return false; }
        var status = Kit.Text("Importing…", "body");
        var progress = new Progress<ImportProgress>(p => status.Text = $"Saved {p.Completed} conversations to {destination.Name}");
        var import = MemoryImportReview.ImportAsync(preview, Store, MemoryGrant.User(destination.Id), onlySuggested, progress, cancellation.Token, retainRaw.IsChecked == true);
        var running = window.Dialogs.ShowAsync("Importing AI history", Kit.Column(8, status, new ProgressBar { IsIndeterminate = true, Height = 4 }), ["Cancel"]);
        if (await Task.WhenAny(import, running) == running)
        {
            cancellation.Cancel(); try { await import; } catch (OperationCanceledException) { }
            await window.Dialogs.MessageAsync("Import stopped", "Completed conversations remain saved. Retry the same export safely; existing IDs are reused."); return false;
        }
        window.Dialogs.Close(-1); await running;
        var result = await import;
        if (register.IsChecked == true && result.Imported > 0) await Task.Run(() => new MemorySourceRegistry(Store).Register(MemoryGrant.User(destination.Id), preview.Provider, System.IO.Path.GetFileName(file), file, "Selected file; manual reviewed sync only; format limitations retained in source metadata"));
        var review = await window.Dialogs.ShowAsync("AI history imported", Kit.Column(8,
            Kit.Text($"Saved {result.Imported} records, including ones that were already here", "subtitle"), Kit.Text($"Assigned to {destination.Name}: {result.Imported}"),
            Kit.Text($"Left outside memory: {result.LeftOut} · Knowledge suggestions: {result.Candidates}"),
            Kit.Text("Suggestions need review before becoming project knowledge. Imported history is not current truth.", "small")), ["Done", "Review suggestions"]);
        if (review == 1) { window.Navigate("memory"); window.Page<MemoryPage>("memory").ShowAttention(destination.Id); }
        return true;
    }
}
