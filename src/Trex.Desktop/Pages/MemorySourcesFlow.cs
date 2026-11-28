using Trex.Core;
using Trex.Core.Memory;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
namespace Trex.Desktop.Pages;

/// <summary>Explicit local source choice. The destination is captured by the constructor before any await.</summary>
public sealed class MemorySourcesFlow(MainWindow window, MemoryProject destination)
{
    // Keep the original stored project spelling: provider hashes/filters can be case-sensitive on Windows.
    private readonly string _projectPath = window.Workspace.Core.SettingsStore.LoadProject(destination.Path).Path;
    private TrexCore Core => window.Workspace.Core;
    public async Task AddAsync()
    {
        var provider = new ComboBox { ItemsSource = new[] { "Codex local app-server", "OpenCode CLI (Limited; fixture coverage)", "Claude Code official SDK helper (Limited; version unverified)", "Gemini CLI project history (Limited; text subset)", "Cloud export / selected file", "Antigravity (limited; schema unavailable)" }, SelectedIndex = 0 };
        AutomationProperties.SetName(provider, "Memory source provider");
        if (await window.Dialogs.ShowAsync("Add memory source", Kit.Column(10, Kit.Text("Destination: " + destination.Name, "subtitle"), provider,
            Kit.Text("Choose the history source explicitly. Local processes may perform their own runtime bookkeeping. History requests do not resume sessions or generate AI output. Nothing is installed or changed in global provider configuration.", "small")), ["Continue", "Cancel"]) != 0) return;
        if (provider.SelectedIndex == 4) { await new MemoryImportWizard(window, destination).ChooseAsync(); return; }
        if (provider.SelectedIndex == 5)
        {
            await window.Dialogs.MessageAsync("Antigravity · limited integration", "Official hooks expose transcript paths, but do not establish a stable transcript row schema. No validated version is enabled in this build. Use Capture from AI with a user-assisted snapshot. T-Rex does not install hooks or inspect private stores."); return;
        }
        var selected = await SelectContextAsync(provider.SelectedIndex);
        if (selected is null) return;
        await ReviewAndSaveAsync(selected.Value.Source, selected.Value.Conversation, register: true);
    }

    public async Task<(RegisteredMemorySource Source, ImportedConversation Conversation)?> SelectContextAsync(int? initialProvider = null)
    {
        var provider = initialProvider ?? 0;
        if (initialProvider is null)
        {
            var choices = new ComboBox { ItemsSource = new[] { "Codex local app-server", "OpenCode CLI (Limited; fixture coverage)", "Claude Code official SDK helper (Limited; version unverified)", "Gemini CLI project history (Limited; text subset)" }, SelectedIndex = 0 };
            AutomationProperties.SetName(choices, "External session provider");
            if (await window.Dialogs.ShowAsync("Choose accessible external context", Kit.Column(10, choices, Kit.Text("Only a selected supported local session is accessible. This cannot read a separate ChatGPT, Claude or Gemini web conversation.", "small")), ["Continue", "Cancel"]) != 0) return null;
            provider = choices.SelectedIndex;
        }
        var id = provider switch { 0 => "codex", 1 => "opencode", 2 => "claude-code", _ => "gemini" };
        var executable = provider == 3 ? "" : provider == 2 ? Core.Platform.FindExecutable("node") : Core.Registry.DetectionForRun(id).Path;
        if (executable is null) throw new InvalidOperationException("The required installed executable was not found. Use the existing Agents setup or a selected export; this flow installs nothing.");
        var location = _projectPath;
        if (provider == 0)
        {
            var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose the Codex home whose local history you authorize", AllowMultiple = false });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } home) return null; location = home;
        }
        if (provider == 2)
        {
            if (await window.Dialogs.ShowAsync("Review Claude SDK helper", Kit.Column(10,
                Kit.Text("Requires an existing official @anthropic-ai/claude-agent-sdk installation with listSessions/getSessionMessages. Select its SDK entry module. No package is downloaded. Importing a module executes that selected module, so choose only a trusted installed SDK.", "body"),
                new Expander { Header = "Exact reviewed helper", Content = Kit.Selectable(ClaudeSdkHistoryReader.Helper, "small") }), ["Choose trusted SDK module", "Cancel"]) != 0) return null;
            var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose installed official Claude SDK sdk.mjs", AllowMultiple = false });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } module) return null; location = module;
        }
        if (provider == 3)
        {
            var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose the Gemini project chats directory you authorize", AllowMultiple = false });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } chats) return null; location = chats;
        }
        string? cursor = null; var seen = new HashSet<string>();
        while (true)
        {
            var page = await MemoryFlowWork.RunAsync(window, "List selected local history", async token =>
            {
                if (provider == 0) { await using var connection = new CodexHistoryConnection(Core.Runner, Core.Platform, executable, location, _projectPath); return await new CodexHistoryReader(connection.CallAsync).ListAsync(_projectPath, cursor, token); }
                if (provider == 1) return await new OpenCodeHistoryReader(executable, Core.Runner.RunAsync).ListAsync(_projectPath, token);
                if (provider == 3) return await new GeminiLocalHistoryReader(location).ListAsync(_projectPath, token);
                return await new ClaudeSdkHistoryReader(executable, location, Core.Runner.RunAsync).ListAsync(_projectPath, token);
            });
            if (page is null) return null;
            var list = new ComboBox { ItemsSource = page.Sessions.Select(s => s.Title + " · " + s.CreatedAt.ToLocalTime().ToString("g")).ToArray(), SelectedIndex = page.Sessions.Count > 0 ? 0 : -1, MaxWidth = 700 };
            AutomationProperties.SetName(list, "Matching project session");
            var choices = page.NextCursor is not null ? new[] { "Preview selected", "Next page", "Cancel" } : new[] { "Preview selected", "Cancel" };
            var action = await window.Dialogs.ShowAsync("Select history session", Kit.Column(10, Kit.Text("Exact project: " + _projectPath, "subtitle"), Kit.Text(page.Coverage, "small"), list,
                Kit.Text(page.Sessions.Count == 0 ? "No matching project sessions on this page. Unknown or other-project metadata is excluded." : "Preview reads visible text only. Attachments, hidden reasoning and tool events are omitted.", "small")), choices);
            if (action == 1 && page.NextCursor is not null)
            {
                if (!seen.Add(page.NextCursor) || seen.Count > 500) throw new InvalidOperationException("Provider pagination exceeded safe limits.");
                cursor = page.NextCursor; continue;
            }
            if (action != 0 || list.SelectedIndex < 0) return null;
            var session = page.Sessions[list.SelectedIndex];
            var source = new RegisteredMemorySource("", destination.Id, id, session.Title, location, session.Coverage, Method: id, Executable: executable, Session: session);
            var chat = await ReadAsync(source);
            return chat is null ? null : (source, chat);
        }
    }
    private Task<ImportedConversation?> ReadAsync(RegisteredMemorySource source) => MemoryFlowWork.RunAsync(window, "Read selected history", async token =>
    {
        if (source.ProjectId != destination.Id || source.Executable is null || source.Session is null) throw new UnauthorizedAccessException("Source is not bound to this project.");
        if (source.Method == "codex") { await using var connection = new CodexHistoryConnection(Core.Runner, Core.Platform, source.Executable, source.Location, _projectPath); return await new CodexHistoryReader(connection.CallAsync).ReadAsync(source.Session, _projectPath, token); }
        if (source.Method == "opencode") return await new OpenCodeHistoryReader(source.Executable, Core.Runner.RunAsync).ReadAsync(source.Session, _projectPath, token);
        if (source.Method == "claude-code") return await new ClaudeSdkHistoryReader(source.Executable, source.Location, Core.Runner.RunAsync).ReadAsync(source.Session, _projectPath, token);
        if (source.Method == "gemini") return await new GeminiLocalHistoryReader(source.Location).ReadAsync(source.Session, _projectPath, token);
        throw new NotSupportedException("Source reader is unavailable.");
    });
    public async Task SyncAsync(RegisteredMemorySource source)
    {
        if (source.Method == "file") { if (await new MemoryImportWizard(window, destination).ReviewAsync(source.Location, source.ArchiveEntry)) new MemorySourceRegistry(Core.Memory).MarkSynced(MemoryGrant.User(destination.Id), source.Id); return; }
        var chat = await ReadAsync(source); if (chat is not null) await ReviewAndSaveAsync(source, chat, register: false);
    }
    private async Task ReviewAndSaveAsync(RegisteredMemorySource source, ImportedConversation chat, bool register)
    {
        var selectedFingerprint = System.Text.Json.JsonSerializer.Serialize(chat, Json.Compact);
        var rows = Kit.Column(8, Kit.Text("Destination: " + destination.Name, "subtitle"), Kit.Text(source.Provider + " · " + chat.Messages.Count + " messages", "body"),
            Kit.Text(chat.SourceMetadata ?? source.Coverage, "small"), Kit.Text("Save retained text evidence locally; derived knowledge remains unverified. Existing source revisions are preserved. No automatic polling.", "small"));
        foreach (var message in chat.Messages.Take(8)) rows.Children.Add(Kit.Selectable(message.Role + ": " + message.Text[..Math.Min(1500, message.Text.Length)], "small"));
        if (await window.Dialogs.ShowAsync("Review selected source", new ScrollViewer { Content = rows, MaxHeight = 440 }, ["Save and register source", "Cancel"]) != 0) return;
        var fresh = await ReadAsync(source); if (fresh is null) return;
        if (System.Text.Json.JsonSerializer.Serialize(fresh, Json.Compact) != selectedFingerprint) throw new InvalidOperationException("Source changed after preview. Refresh it before approving.");
        var grant = MemoryGrant.User(destination.Id);
        await Task.Run(() =>
        {
            var importId = new MemoryIngestion(Core.Memory).ImportRevision(grant, fresh with { RawJson = null });
            new MemoryIntelligence(Core.Memory).Extract(grant, importId);
            var registry = new MemorySourceRegistry(Core.Memory);
            var registered = register ? registry.RegisterLocal(grant, source.Provider, source.Executable!, source.Location, source.Session!) : source;
            registry.MarkSynced(grant, registered.Id);
        });
        await window.Dialogs.MessageAsync("Source saved", "The selected text snapshot is saved in " + destination.Name + ". Manual Sync previews and revalidates future revisions. Disconnect stops reads and retains existing evidence.");
    }
}

internal static class MemoryFlowWork
{
    internal static async Task<T?> RunAsync<T>(MainWindow window, string title, Func<CancellationToken, Task<T>> work) where T : class
    {
        using var cancellation = new CancellationTokenSource(); var task = Task.Run(() => work(cancellation.Token));
        var waiting = window.Dialogs.ShowAsync(title, Kit.Column(8, Kit.Text("Bounded local operation; destination remains the selected project.", "body"), new ProgressBar { IsIndeterminate = true, Height = 4 }), ["Cancel"]);
        if (await Task.WhenAny(task, waiting) == waiting) { cancellation.Cancel(); try { await task; } catch (OperationCanceledException) { } return null; }
        window.Dialogs.Close(-1); await waiting; return await task;
    }
}
