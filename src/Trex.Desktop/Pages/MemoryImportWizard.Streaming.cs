using Trex.Core.Memory;
using Trex.Core.Runtime;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

public sealed partial class MemoryImportWizard
{
    private static async Task<bool> IsArrayAsync(string file)
    {
        MemorySelectedFiles.DemandRegular(file);
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1024, true);
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[1024]; var read = await reader.ReadAsync(buffer);
        return buffer.Take(read).FirstOrDefault(character => !char.IsWhiteSpace(character)) == '[';
    }

    private async Task<bool> ReviewStreamingAsync(string file, string? archiveEntry)
    {
        var service = new MemoryStreamingReview(Store);
        var preview = await MemoryFlowWork.RunAsync(window, "Preview AI history", token => service.PreviewAsync(file, archiveEntry, token));
        if (preview is null) return false;
        var suggested = preview.Summaries.Count(item => item.SuggestedProject == destination.Id);
        var assignment = new ComboBox { ItemsSource = new[] { "Only exact matches for " + destination.Name, "All selected conversations to " + destination.Name }, SelectedIndex = 0 };
        AutomationProperties.SetName(assignment, "Import assignment");
        var chosen = preview.Summaries.Where(item => item.Problem is null).Select(item => item.Index).ToHashSet();
        var rows = Kit.Column(6); var pageLabel = Kit.Text("", "caption"); int page = 0;
        void ShowPage()
        {
            rows.Children.Clear();
            pageLabel.Text = $"Page {page + 1} of {Math.Max(1, (preview.Summaries.Count + 99) / 100)} · {chosen.Count} selected";
            foreach (var summary in preview.Summaries.Skip(page * 100).Take(100))
            {
                var check = new CheckBox { Content = Redactor.Redact(summary.Title + (summary.Problem is null ? "" : ": " + summary.Problem)), IsChecked = chosen.Contains(summary.Index), IsEnabled = summary.Problem is null };
                check.IsCheckedChanged += (_, _) => { if (check.IsChecked == true) chosen.Add(summary.Index); else chosen.Remove(summary.Index); pageLabel.Text = $"Page {page + 1} · {chosen.Count} selected"; };
                rows.Children.Add(check);
            }
        }
        var retainRaw = new CheckBox { Content = "Keep the raw source text (it may include tool output or personal data)", IsChecked = false };
        var register = new CheckBox { Content = "Remember this selected export as a manual source", IsChecked = true };
        var body = Kit.Column(10, Kit.Text($"Detected: {preview.Provider} · {preview.Summaries.Count} conversations/activity entries", "subtitle"),
            Kit.Text("Destination: " + destination.Name, "body"),
            Kit.Text($"Exact project matches: {suggested}. Uncertain entries stay outside memory unless explicitly assigned. Snapshot/activity exports are not reconstructed into full chats.", "small"),
            assignment, retainRaw, register,
            Kit.Wrap(Kit.Button("Previous page", () => { if (page > 0) { page--; ShowPage(); } }, "subtle"),
                Kit.Button("Next page", () => { if ((page + 1) * 100 < preview.Summaries.Count) { page++; ShowPage(); } }, "subtle"),
                Kit.Button("Select none", () => { chosen.Clear(); ShowPage(); }, "subtle"), pageLabel),
            new ScrollViewer { Content = rows, MaxHeight = 240 });
        ShowPage();
        if (await window.Dialogs.ShowAsync("Review import", body, ["Import selected", "Cancel"]) != 0) return false;
        var selected = preview.Summaries.Where(item => chosen.Contains(item.Index) && (assignment.SelectedIndex == 1 || item.SuggestedProject == destination.Id)).Select(item => item.Index).ToHashSet();
        if (selected.Count == 0) { await window.Dialogs.MessageAsync("Nothing assigned", "Select entries and use exact matches, or explicitly assign selected entries to this project."); return false; }
        var keepRaw = retainRaw.IsChecked == true;
        var result = await MemoryFlowWork.RunAsync(window, "Importing AI history", token => service.ImportAsync(preview, MemoryGrant.User(destination.Id), selected, token: token, retainRaw: keepRaw));
        if (result is null) { await window.Dialogs.MessageAsync("Import stopped", "Completed conversations remain saved. Retry the same export safely; uncommitted staging is removed."); return false; }
        if (register.IsChecked == true) await Task.Run(() => new MemorySourceRegistry(Store).Register(MemoryGrant.User(destination.Id), preview.Provider, Path.GetFileName(file), file,
            "Explicit selected export; bounded manual sync; provider coverage limitations apply.", archiveEntry));
        var choice = await window.Dialogs.ShowAsync("History imported", Kit.Column(8,
            Kit.Text($"Saved {result.Imported} records, including ones that were already here", "subtitle"), Kit.Text($"Assigned to {destination.Name}: {result.Imported}"),
            Kit.Text($"Left outside memory: {result.LeftOut} · Knowledge suggestions: {result.Candidates}"), Kit.Text("Imported history remains unverified. Current source and tests take authority.", "small")), ["Done", "Review suggestions"]);
        if (choice == 1) { window.Navigate("memory"); window.Page<MemoryPage>("memory").ShowAttention(destination.Id); }
        return true;
    }
}
