using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Trex.Desktop.Pages;

public sealed partial class HomePage
{
    /// <summary>Edit and Undo from here (icon buttons) for one of the user's messages.</summary>
    private Control RewindActions(Session turn, Func<Border> message)
    {
        Button Action(string icon, string text, string tip, Func<Task> run)
        {
            var button = new Button { Content = Icons.Icon(icon, 16), Padding = new Thickness(7), MinHeight = 32, MinWidth = 32 };
            button.Classes.Add("subtle");
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetName(button, text + ": " + Shorten(turn.Request));
            button.Click += async (_, _) => await run();
            return button;
        }
        var row = Kit.Row(0,
            Action(Icons.Pencil, "Edit", "Edit: change this message and go on from here", () => { EditInPlace(message(), turn); return Task.CompletedTask; }),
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
        if (Workspace.IsRunning) { Window.Toast("A request is running", "Stop it before removing earlier messages.", ToastKind.Info); return; }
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

    private string? _editing;
    private Action? _closeEdit;
    private bool _replacing;

    /// <summary>
    /// The message turns into a box where it stands. Sending it takes the chat back to this point and goes on from the new words; the chat
    /// stays the same one.
    /// </summary>
    private void EditInPlace(Border whole, Session turn)
    {
        if (_replacing) return;
        _closeEdit?.Invoke();
        if (whole.Child is not { } shown) return;
        _editing = turn.Id;
        var box = new TextBox { Text = turn.Request, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinHeight = 60, MaxHeight = 360 };
        AutomationProperties.SetName(box, "Edit your message");
        var send = Kit.Button("Send", () => { }, "primary");
        var cancel = Kit.Button("Cancel", () => { }, "subtle");
        void Close()
        {
            _editing = null;
            _closeEdit = null;
            whole.Child = shown;
            whole.MinWidth = 0;
        }
        _closeEdit = Close;
        async Task SendEditAsync()
        {
            var text = (box.Text ?? "").Trim();
            if (text.Length == 0 || _replacing) return;
            _replacing = true;
            send.IsEnabled = false;
            // What was waiting to go out after this answer belongs to the part that goes away.
            _afterRun = null;
            RefreshConnectionStatus();
            try
            {
                if (await Workspace.EditMessageAsync(turn, text)) { _editing = null; _closeEdit = null; return; }
                // The chat is still as it was: the box stays open with the new words. Once the old part is gone, they wait in the composer.
                if (Workspace.ConversationTurns().Any(item => item.Id == turn.Id)) { send.IsEnabled = true; return; }
                _editing = null;
                _closeEdit = null;
                if (string.IsNullOrWhiteSpace(_composer.Text)) SetRequest(text);
            }
            finally { _replacing = false; }
        }
        send.Click += (_, _) => _ = SendEditAsync();
        cancel.Click += (_, _) => Close();
        box.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.Key == Key.Escape) { Close(); args.Handled = true; }
            else if (args.Key == Key.Enter && !args.KeyModifiers.HasFlag(KeyModifiers.Shift)) { _ = SendEditAsync(); args.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var later = LaterTurns(turn, false);
        var note = Kit.Text(EditNote(later, Workspace.IsRunning), "caption", "Text2Brush");
        note.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var buttons = Kit.Row(8, cancel, send);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        whole.MinWidth = Math.Min(560, Math.Max(280, _thread.Bounds.Width - 40));
        whole.Child = Kit.Column(8, box, note, buttons);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { box.Focus(); box.CaretIndex = box.Text?.Length ?? 0; });
    }

    /// <summary>One line on what sending the edited message does.</summary>
    internal static string EditNote(int later, bool running) =>
        "The chat goes back to here and continues from the new text."
        + (running ? " The work in progress stops first." : "")
        + (later > 0 ? $" The {later} message{(later == 1 ? "" : "s")} after it go{(later == 1 ? "es" : "")} away." : "");
}
