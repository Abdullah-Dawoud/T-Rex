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

    private string Consequence(Session turn, int removed, bool hasSnapshot) =>
        $"{removed} turn{(removed == 1 ? "" : "s")} will be deleted from this computer. The next answer is built only from what remains. "
        + (hasSnapshot ? "Project files go back to how they were before those turns (files created since are removed, including changes you made yourself in that time). " : "")
        + "This cannot be undone.";

    private bool WillRestoreFiles(Session turn, bool keepTarget)
    {
        if (Workspace.Project is null) return false;
        var split = ConversationRewind.Split(Workspace.ConversationTurns(), turn.Id, keepTarget);
        return split is { } value && ConversationRewind.EarliestSnapshot(value.Removed) is not null;
    }

    private async Task UndoFromAsync(Session turn)
    {
        var files = WillRestoreFiles(turn, keepTarget: false);
        if (!await Window.ConfirmAsync("Undo from this message?", Consequence(turn, LaterTurns(turn, true), files), "Undo", "Cancel")) return;
        var text = turn.Request;
        if ((await Workspace.RewindAsync(turn.Id, keepTarget: false, restoreFiles: true)).Ok) SetRequest(text);
    }

    private async Task EditMessageAsync(Session turn)
    {
        var box = new TextBox { Text = turn.Request, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinWidth = 420, MinHeight = 120 };
        AutomationProperties.SetName(box, "Edited message");
        var files = WillRestoreFiles(turn, keepTarget: false);
        var note = Kit.Text(Consequence(turn, LaterTurns(turn, true), files).Replace(" This cannot be undone.", "") + " The edited message then runs again from here.", "caption");
        note.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        if (await Window.Dialogs.ShowAsync("Edit message", Kit.Column(10, box, note), ["Save and run", "Cancel"], 0, 1) != 0) return;
        var edited = (box.Text ?? "").Trim();
        if (edited.Length == 0) return;
        var (ok, continueFrom) = await Workspace.RewindAsync(turn.Id, keepTarget: false, restoreFiles: true);
        if (ok) _ = Workspace.StartAsync(edited, continueFrom: continueFrom);
    }
}
