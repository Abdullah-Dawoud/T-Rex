using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Trex.Desktop.Pages;

public sealed partial class HomePage
{
    /// <summary>Edit and Undo from here (icon buttons) for one of the user's messages.</summary>
    private Control RewindActions(Session turn)
    {
        Button Action(string icon, string text, string tip, Func<Task> run)
        {
            var button = new Button { Content = Icons.Icon(icon, 16), Padding = new Thickness(7), MinHeight = 32, MinWidth = 32 };
            button.Classes.Add("subtle");
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetName(button, text + ": " + Shorten(turn.Request));
            button.Click += async (_, _) => { if (!Workspace.IsRunning) await run(); else Window.Toast("A request is running", "Stop it before changing earlier messages.", ToastKind.Info); };
            return button;
        }
        var row = Kit.Row(0,
            Action(Icons.Pencil, "Edit", "Edit: change this message and run it again from here", () => EditMessageAsync(turn)),
            Action(Icons.UndoCircle, "Undo from here", "Undo from here: remove this message and everything after it; the text returns to the box", () => UndoFromAsync(turn)));
        row.HorizontalAlignment = HorizontalAlignment.Right;
        return row;
    }

    private static string Shorten(string text) => text.Length <= 60 ? text : text[..60] + "...";

    private int LaterTurns(Session turn, bool includeTurn)
    {
        var turns = Workspace.ConversationTurns();
        var index = turns.FindIndex(item => item.Id == turn.Id);
        return index < 0 ? 0 : turns.Count - index - (includeTurn ? 0 : 1);
    }

    /// <summary>The warning follows the choice: keeping the files must not read as if they were about to be removed.</summary>
    internal static string ConsequenceText(int removed, bool restoreFiles, bool keepFiles) =>
        $"{removed} turn{(removed == 1 ? "" : "s")} will be deleted from this computer. The next answer is built only from what remains. "
        + (restoreFiles
            ? "Project files go back to how they were before those turns (files created since are removed, including changes you made yourself in that time). "
            : keepFiles ? "Project files stay as they are now, including changes you made yourself. " : "")
        + "This cannot be undone.";

    private string Consequence(Session turn, int removed, bool hasSnapshot) => ConsequenceText(removed, hasSnapshot, keepFiles: false);

    private bool WillRestoreFiles(Session turn, bool keepTarget)
    {
        if (Workspace.Project is null) return false;
        var split = ConversationRewind.Split(Workspace.ConversationTurns(), turn.Id, keepTarget);
        return split is { } value && ConversationRewind.EarliestSnapshot(value.Removed) is not null;
    }

    private async Task UndoFromAsync(Session turn)
    {
        var files = WillRestoreFiles(turn, keepTarget: false);
        var removed = LaterTurns(turn, true);
        // Undo used to restore the project files without offering a choice, which could delete work the reader did in them.
        var keep = new CheckBox { Content = "Keep my changes when I undo", IsChecked = true };
        AutomationProperties.SetName(keep, "Keep my changes when I undo");
        var warning = Kit.Text(ConsequenceText(removed, restoreFiles: false, keepFiles: files), "caption");
        warning.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        keep.IsCheckedChanged += (_, _) => warning.Text = ConsequenceText(removed, restoreFiles: false, keepFiles: files);
        var body = Kit.Column(10, warning, files ? keep : null);
        if (await Window.Dialogs.ShowAsync("Undo from this message?", body, ["Undo", "Cancel"], 0, 1) != 0) return;
        var text = turn.Request;
        var restoreFiles = files && keep.IsChecked != true;
        if ((await Workspace.RewindAsync(turn.Id, keepTarget: false, restoreFiles: restoreFiles)).Ok) SetRequest(text);
    }

    /// <summary>
    /// What "Delete the rest and run" will do, with the real number of turns. The number comes from the loaded thread, not from the rendered list, so
    /// a collapsed or filtered view cannot change it.
    /// </summary>
    internal static string EditReplaceNote(int removed, bool files) =>
        $"{removed} turn{(removed == 1 ? "" : "s")} will be deleted from this computer, and the next answer is built only from what remains. "
        + (files ? "Project files go back to how they were before those turns unless you keep your changes. " : "")
        + "This cannot be undone.";

    /// <summary>
    /// Editing an earlier message. Two honest paths, the safe one first: a new chat that deletes nothing, or deleting the rest and running from here.
    /// The old dialog offered only the second, called it "Save and run", and put the project files back without asking - which deleted work the person
    /// had done themselves since, and could not be undone.
    /// </summary>
    private async Task EditMessageAsync(Session turn)
    {
        var box = new TextBox { Text = turn.Request, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinWidth = 420, MinHeight = 120 };
        AutomationProperties.SetName(box, "Edited message");
        var files = WillRestoreFiles(turn, keepTarget: false);
        var removed = LaterTurns(turn, true);
        var newChat = Kit.Text("A new chat does not carry this thread's context: it starts from the edited message alone.", "caption");
        newChat.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var replace = Kit.Text(EditReplaceNote(removed, files), "caption");
        replace.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var keep = new CheckBox { Content = "Keep my project changes", IsChecked = true };
        AutomationProperties.SetName(keep, "Keep my project changes");
        var body = Kit.Column(10, box, newChat, replace, files ? keep : null);
        // The default click deletes nothing; the path that deletes work has to be chosen on purpose.
        var choice = await Window.Dialogs.ShowAsync("Edit message", body, ["Run in a new chat", "Delete the rest and run", "Cancel"], 0, 2);
        var edited = (box.Text ?? "").Trim();
        if (edited.Length == 0 || choice == 2) return;
        if (choice == 0)
        {
            Workspace.ClearSession();
            _ = Workspace.StartAsync(edited);
            return;
        }
        // Honour the tick rather than hardcoding the restore: with it, the files stay exactly as they are, including work done since.
        var restoreFiles = files && keep.IsChecked != true;
        var (ok, continueFrom) = await Workspace.RewindAsync(turn.Id, keepTarget: false, restoreFiles: restoreFiles);
        if (ok) _ = Workspace.StartAsync(edited, continueFrom: continueFrom);
    }

}
