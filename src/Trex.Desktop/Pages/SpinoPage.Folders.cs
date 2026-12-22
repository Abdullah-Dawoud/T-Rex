using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Trex.Core.Spino;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// Spino's folders: chats grouped under a name ("Applications"), each folder with references (a CV, a folder of certificates) that
/// Spino reads for every chat in it. The same folders are Spino's projects, so its tools find the person's details there.
/// </summary>
public sealed partial class SpinoPage
{
    internal SpinoProjects Projects => new(Data.Folder);

    /// <summary>Asks for a name and makes a folder; with <paramref name="moveCurrent"/> the open chat goes into it.</summary>
    internal async Task NewFolderAsync(bool moveCurrent = false)
    {
        var name = new TextBox { PlaceholderText = "Applications" };
        AutomationProperties.SetName(name, "Folder name");
        var body = Kit.Column(8, Kit.Text("Chats in a folder share its references (a CV, documents) and Spino reads them before asking you.", "small"), name);
        if (await Window.Dialogs.ShowAsync("New folder", body, ["Create", "Cancel"], 0, 1) != 0 || string.IsNullOrWhiteSpace(name.Text)) return;
        CreateFolder(name.Text!, moveCurrent ? CurrentChatId : null);
    }

    /// <summary>Makes a folder (and puts a chat in it), for the dialog and for tests.</summary>
    internal void CreateFolder(string name, string? chatId = null)
    {
        try
        {
            var project = Projects.Create(name);
            if (chatId is not null) Projects.Move(chatId, project.Name);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        { Window.Toast("Couldn't make the folder", ex.Message, ToastKind.Error); }
        ChatsChanged?.Invoke();
    }

    /// <summary>Asks for a folder's new name.</summary>
    internal async Task RenameFolderAsync(string folder)
    {
        var name = new TextBox { Text = folder };
        AutomationProperties.SetName(name, "Folder name");
        name.AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { name.Focus(); name.SelectAll(); });
        var body = Kit.Column(8, Kit.Text("Its chats and references stay as they are.", "small"), name);
        if (await Window.Dialogs.ShowAsync("Rename folder", body, ["Rename", "Cancel"], 0, 1) != 0 || string.IsNullOrWhiteSpace(name.Text)) return;
        RenameFolder(folder, name.Text!);
    }

    /// <summary>Raised when a folder has a new name (old name, new name), before the list is read again.</summary>
    internal event Action<string, string>? FolderRenamed;

    /// <summary>Renames a folder, for the dialog and for tests.</summary>
    internal void RenameFolder(string folder, string name)
    {
        name = name.Trim();
        if (name == folder) return;
        try
        {
            Projects.Rename(folder, name);
            FolderRenamed?.Invoke(folder, name);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        { Window.Toast("Couldn't rename the folder", ex is ArgumentException { ParamName.Length: > 0 } ? ex.Message.Split(" (Parameter")[0] : ex.Message, ToastKind.Error); }
        ChatsChanged?.Invoke();
    }

    internal void MoveChat(string chatId, string? folder)
    {
        try { Projects.Move(chatId, folder); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        { Window.Toast("Couldn't move the chat", ex.Message, ToastKind.Error); }
        ChatsChanged?.Invoke();
    }

    internal void NewChatIn(string folder)
    {
        NewChat();
        MoveChat(CurrentChatId, folder);
    }

    internal void DeleteFolder(string folder)
    {
        try { Projects.Delete(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Window.Toast("Couldn't delete the folder", ex.Message, ToastKind.Error); }
        ChatsChanged?.Invoke();
    }

    /// <summary>Adds a reference to a folder: a file (files: true) or a folder chosen on this computer.</summary>
    internal async Task AddReferenceAsync(string folder, bool files)
    {
        var paths = new List<string>();
        if (files)
        {
            var picked = await Window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Add references to " + folder, AllowMultiple = true });
            paths.AddRange(picked.Select(file => file.TryGetLocalPath()).OfType<string>());
        }
        else
        {
            var picked = await Window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Add a folder to " + folder, AllowMultiple = false });
            paths.AddRange(picked.Select(item => item.TryGetLocalPath()).OfType<string>());
        }
        foreach (var path in paths) AddReference(folder, path);
    }

    internal void AddReference(string folder, string path)
    {
        try { Projects.AddReference(folder, path); }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException)
        { Window.Toast("Couldn't add the reference", ex.Message, ToastKind.Error); }
        ChatsChanged?.Invoke();
    }

    /// <summary>Opens a reference with the program Windows opens it with.</summary>
    internal void OpenReference(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) { Window.Toast("It isn't there anymore", path, ToastKind.Error); return; }
        try { Workspace.Core.Platform.OpenPath(path); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { Window.Toast("Couldn't open it", ex.Message, ToastKind.Error); }
    }

    internal void RemoveReference(string folder, string path)
    {
        try { Projects.RemoveReference(folder, path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Window.Toast("Couldn't remove the reference", ex.Message, ToastKind.Error); }
        ChatsChanged?.Invoke();
    }
}
