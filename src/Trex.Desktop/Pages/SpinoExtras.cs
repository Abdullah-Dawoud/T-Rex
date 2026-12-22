using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Trex.Core.Spino;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// Spino's own windows, opened from the left sidebar in the middle of the app: contacts, routines and today's tasks. They follow the
/// graduation project's ideas (nicknames, several ways to reach someone, named routines that run in one go, a day planner in
/// sections) in T-Rex's look. Each is a list on one side and its editor on the other, so nothing is hidden behind another click.
/// </summary>
public sealed partial class SpinoPage
{
    private const double ExtrasHeight = 540;

    /// <summary>The window open now, for tests: "الكونتاكتس", "الروتينات", "المهام" or "".</summary>
    internal string OpenExtra { get; private set; } = "";

    private Task ShowExtraAsync(string title, Control body)
    {
        OpenExtra = title;
        body.FlowDirection = FlowDirection.LeftToRight;
        return Window.Dialogs.ShowAsync(title, body, ["OK"], maxWidth: 940).ContinueWith(_ => Dispatcher.UIThread.Post(() => OpenExtra = ""),
            TaskScheduler.Default);
    }

    private static TextBox Box(string placeholder, string name, bool multiline = false)
    {
        var box = new TextBox { PlaceholderText = placeholder, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (multiline) { box.AcceptsReturn = true; box.TextWrapping = TextWrapping.Wrap; box.MinHeight = 120; }
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static Control Labeled(string label, Control field) => Kit.Column(4, Kit.Text(label, "caption", "Text2Brush"), field);

    private static Border Avatar(string name, double size = 34)
    {
        var letter = name.Trim().Length > 0 ? name.Trim()[..1] : "?";
        var border = new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
            Child = new TextBlock { Text = letter, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#48E5C2"), 0), new GradientStop(Color.Parse("#4F7CFF"), 0.6), new GradientStop(Color.Parse("#9B5CFF"), 1) },
            },
        };
        return border;
    }

    /// <summary>A list on the right (in Arabic order) and the editor beside it, at a fixed height so the window doesn't jump.</summary>
    private static Grid ListAndEditor(Control list, Control editor)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("280,*"), ColumnSpacing = 16, Height = ExtrasHeight };
        var left = new Border { Child = list, CornerRadius = new CornerRadius(12), Padding = new Thickness(8) };
        left.Res(Border.BackgroundProperty, "Surface2Brush");
        grid.Children.Add(left);
        var right = new ScrollViewer { Content = editor, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private static Button ListRow(Control content, bool selected, Action click, string name)
    {
        var button = new Button { Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6) };
        button.Classes.Add("nav");
        button.Classes.Set("active", selected);
        button.Click += (_, _) => click();
        AutomationProperties.SetName(button, name);
        return button;
    }

    // ── contacts ────────────────────────────────────────────────────────

    /// <summary>
    /// Contacts: everyone Spino can reach by name or nickname. A WhatsApp number or a WhatsApp username is enough; phone and email are
    /// optional. Everything stays in contacts.json on this computer.
    /// </summary>
    internal Task OpenContactsAsync() => ShowExtraAsync("Contacts", BuildContacts());

    private Control BuildContacts()
    {
        var search = Box("Search by name or nickname", "Search contacts");
        var list = Kit.Column(2);
        var status = Kit.Text("", "small");
        var name = Box("Name", "Contact name");
        var aliases = Box("Other names, separated by commas", "Nicknames");
        var whatsapp = Box("WhatsApp number with country code: +20…", "WhatsApp number");
        var username = Box("Or WhatsApp username", "WhatsApp username");
        var phone = Box("Other phone (optional)", "Phone");
        var email = Box("Email (optional)", "Email");
        var notes = Box("Notes (optional)", "Notes", multiline: true);
        notes.MinHeight = 70;
        string? editing = null;
        var header = Kit.Row(10, Avatar("+", 44), Kit.Column(2, Kit.Text("New contact", "subtitle"), Kit.Text("Enter the name and a WhatsApp number or username.", "small")));

        void Fill(SpinoContact? contact)
        {
            editing = contact?.Id;
            name.Text = contact?.FullName ?? "";
            aliases.Text = contact is null ? "" : string.Join(", ", contact.Aliases);
            whatsapp.Text = contact?.WhatsApp.FirstOrDefault() ?? "";
            username.Text = contact?.Usernames.FirstOrDefault() ?? "";
            phone.Text = contact?.Phones.FirstOrDefault() ?? "";
            email.Text = contact?.Emails.FirstOrDefault() ?? "";
            notes.Text = contact?.Notes ?? "";
            header.Children[0] = Avatar(contact?.FullName ?? "+", 44);
            ((TextBlock)((StackPanel)header.Children[1]).Children[0]).Text = contact?.FullName ?? "New contact";
            status.Text = "";
            Refresh();
        }

        void Refresh()
        {
            list.Children.Clear();
            var query = (search.Text ?? "").Trim();
            var all = Data.Contacts();
            var shown = all.Where(c => query.Length == 0 || c.FullName.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || c.Aliases.Any(a => a.Contains(query, StringComparison.CurrentCultureIgnoreCase))).OrderBy(c => c.FullName, StringComparer.CurrentCulture).ToList();
            var add = Kit.Button("New contact", () => Fill(null), "subtle", Icons.Plus);
            AutomationProperties.SetName(add, "New contact");
            list.Children.Add(add);
            foreach (var contact in shown)
            {
                var reach = contact.WhatsApp.FirstOrDefault() ?? (contact.Usernames.FirstOrDefault() is { } user ? "@" + user : contact.Phones.FirstOrDefault() ?? "");
                var line = Kit.Row(10, Avatar(contact.FullName), Kit.Column(1, Kit.Text(contact.FullName, "body"),
                    Kit.Text(contact.Aliases.Count > 0 ? string.Join(", ", contact.Aliases) : reach, "caption", "Text3Brush")));
                var captured = contact;
                list.Children.Add(ListRow(line, contact.Id == editing, () => Fill(captured), contact.FullName));
            }
            if (all.Count == 0) list.Children.Add(Kit.Text("No contacts yet. Add the first one here →", "small"));
            else if (shown.Count == 0) list.Children.Add(Kit.Text("No one by that name.", "small"));
        }

        void Save()
        {
            var number = (whatsapp.Text ?? "").Trim();
            var user = (username.Text ?? "").Trim().TrimStart('@');
            if ((name.Text ?? "").Trim().Length == 0) { status.Text = "Enter the name first."; return; }
            if (number.Length > 0 && !LooksLikeNumber(number)) { status.Text = "The WhatsApp number needs digits with the country code, like +201001234567."; return; }
            if (user.Length > 0 && (user.Length > 64 || user.Any(char.IsWhiteSpace))) { status.Text = "The username can't have spaces."; return; }
            try
            {
                var saved = Data.SaveContact(new SpinoContact(editing ?? "", name.Text!.Trim(), Split(aliases.Text),
                    One(phone.Text), One(number), One(email.Text), (notes.Text ?? "").Trim()) { Usernames = One(user) });
                editing = saved.Id;
                status.Text = "Saved.";
                Refresh();
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { status.Text = "Couldn't save it: " + ex.Message; }
        }

        var save = Kit.Button("Save", Save, "primary", Icons.Check);
        AutomationProperties.SetName(save, "Save contact");
        var delete = ConfirmButton("Delete", "Delete contact", () =>
        {
            if (editing is null) return;
            Data.DeleteContact(editing);
            Fill(null);
        });
        search.TextChanged += (_, _) => Refresh();
        var listPanel = new DockPanel();
        DockPanel.SetDock(search, Dock.Top);
        search.Margin = new Thickness(0, 0, 0, 8);
        listPanel.Children.Add(search);
        listPanel.Children.Add(new ScrollViewer { Content = list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var editor = Kit.Column(12, header, Labeled("Name", name), Labeled("Other names (nicknames)", aliases),
            new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 10, Children = { Labeled("WhatsApp number", whatsapp), Col(Labeled("Or username", username), 1) } },
            new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 10, Children = { Labeled("Phone", phone), Col(Labeled("Email", email), 1) } },
            Labeled("Notes", notes), Kit.Row(8, save, delete), status);
        editor.Margin = new Thickness(4, 0, 8, 0);
        Fill(null);
        return ListAndEditor(listPanel, editor);
    }

    private static Control Col(Control control, int column) { Grid.SetColumn(control, column); return control; }

    private static List<string> One(string? value) => string.IsNullOrWhiteSpace(value) ? [] : [value.Trim()];

    internal static bool LooksLikeNumber(string value)
    {
        var digits = value.Count(char.IsAsciiDigit);
        return digits is >= 8 and <= 15 && value.All(c => char.IsAsciiDigit(c) || c is '+' or ' ' or '-' or '(' or ')');
    }

    // ── routines ────────────────────────────────────────────────────────

    /// <summary>Routines: a name and its steps, one per line, in the words Spino understands. "شغل روتين الصبح" runs them in order.</summary>
    internal Task OpenRoutinesAsync() => ShowExtraAsync("Routines", BuildRoutines());

    private Control BuildRoutines()
    {
        var list = Kit.Column(2);
        var status = Kit.Text("", "small");
        var name = Box("Routine name", "Routine name");
        var description = Box("What it does (optional)", "Routine description");
        var steps = Box("One step per line, in the words you'd say to Spino", "Routine steps", multiline: true);
        steps.MinHeight = 200;
        string? editing = null;
        var title = Kit.Text("New routine", "subtitle");
        var run = Kit.Button("Run now", () => { }, "subtle", Icons.Play);
        AutomationProperties.SetName(run, "Run routine");

        void Fill(SpinoRoutine? routine)
        {
            editing = routine?.Name;
            name.Text = routine?.Name ?? "";
            description.Text = routine?.Description ?? "";
            steps.Text = routine is null ? "" : string.Join("\n", routine.Steps);
            title.Text = routine?.Name ?? "New routine";
            run.IsEnabled = routine is not null;
            status.Text = "";
            Refresh();
        }

        void Refresh()
        {
            list.Children.Clear();
            var add = Kit.Button("New routine", () => Fill(null), "subtle", Icons.Plus);
            AutomationProperties.SetName(add, "New routine");
            list.Children.Add(add);
            var all = Data.Routines();
            foreach (var routine in all)
            {
                var line = Kit.Row(10, Kit.Icon(Icons.Repeat, 18, "AccentBrush"), Kit.Column(1, Kit.Text(routine.Name, "body"),
                    Kit.Text(routine.Steps.Count + " steps" + (routine.Description.Length > 0 ? " · " + routine.Description : ""), "caption", "Text3Brush")));
                var captured = routine;
                list.Children.Add(ListRow(line, routine.Name == editing, () => Fill(captured), routine.Name));
            }
            if (all.Count == 0) list.Children.Add(Kit.Text("No routines yet. Name one and write its steps.", "small"));
        }

        void Save()
        {
            var lines = (steps.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if ((name.Text ?? "").Trim().Length == 0) { status.Text = "Name the routine first."; return; }
            if (lines.Count == 0) { status.Text = "Write at least one step."; return; }
            try
            {
                var saved = Data.SaveRoutine(new SpinoRoutine(name.Text!.Trim(), (description.Text ?? "").Trim(), lines), editing);
                editing = saved.Name;
                title.Text = saved.Name;
                run.IsEnabled = true;
                status.Text = "Saved. Say \"run routine " + saved.Name + "\" or press Run now.";
                Refresh();
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { status.Text = "Couldn't save it: " + ex.Message; }
        }

        run.Click += (_, _) =>
        {
            if (editing is null) return;
            Window.Dialogs.Close(0);
            ShowSection("Chat");
            SendText("run routine " + editing);
        };
        var save = Kit.Button("Save", Save, "primary", Icons.Check);
        AutomationProperties.SetName(save, "Save routine");
        var delete = ConfirmButton("Delete", "Delete routine", () =>
        {
            if (editing is null) return;
            Data.DeleteRoutine(editing);
            Fill(null);
        });
        var editor = Kit.Column(12, title, Labeled("Name", name), Labeled("Description", description),
            Labeled("Steps", steps), Kit.Text("Messages in a routine still wait for your OK before they're sent.", "caption", "Text3Brush"),
            Kit.Row(8, save, run, delete), status);
        editor.Margin = new Thickness(4, 0, 8, 0);
        Fill(null);
        return ListAndEditor(new ScrollViewer { Content = list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, editor);
    }

    // ── today's tasks ───────────────────────────────────────────────────

    /// <summary>The day planner: late, today, coming up and done, like the graduation project's planner.</summary>
    internal Task OpenTasksAsync() => ShowExtraAsync("Tasks", BuildTasks());

    private Control BuildTasks()
    {
        var input = Box("New task…", "New task");
        var day = new ComboBox { ItemsSource = new[] { "Today", "Tomorrow" }, SelectedIndex = 0, MinWidth = 110 };
        AutomationProperties.SetName(day, "Task day");
        var sections = Kit.Column(14);
        var today = () => DateOnly.FromDateTime(DateTime.Now);

        void Refresh()
        {
            sections.Children.Clear();
            var all = Data.Tasks();
            DateOnly Day(SpinoTask task) => DateOnly.TryParse(task.ScheduledDate, out var date) ? date : today();
            var late = all.Where(t => !t.Done && Day(t) < today()).ToList();
            var now = all.Where(t => !t.Done && Day(t) == today()).ToList();
            var later = all.Where(t => !t.Done && Day(t) > today()).OrderBy(Day).ToList();
            var done = all.Where(t => t.Done).ToList();
            Section("Overdue", "DangerBrush", late, true);
            Section("Today", "WarningBrush", now, true);
            Section("Coming up", "InfoBrush", later, false);
            Section("Done", "SuccessBrush", done, false);
            if (all.Count == 0) sections.Children.Add(Kit.Text("No tasks. Add one above, or tell Spino \"add a task…\".", "small"));
        }

        void Section(string title, string color, IReadOnlyList<SpinoTask> tasks, bool canDefer)
        {
            if (tasks.Count == 0) return;
            var rows = Kit.Column(4);
            rows.Children.Add(Kit.Row(6, Kit.Text(title, "subtitle", color), Kit.Badge(tasks.Count.ToString(), Tone.Neutral, "")));
            foreach (var task in tasks)
            {
                var check = new CheckBox { IsChecked = task.Done, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(check, task.Text);
                var text = Kit.Text(task.Text, "body");
                if (task.Done) text.TextDecorations = TextDecorations.Strikethrough;
                text.VerticalAlignment = VerticalAlignment.Center;
                var captured = task;
                check.IsCheckedChanged += (_, _) => { Data.SetTaskDone(captured.Id, check.IsChecked == true); Dispatcher.UIThread.Post(Refresh); };
                var actions = Kit.Row(4);
                if (canDefer)
                {
                    var tomorrow = Kit.Button("Tomorrow", () => { Data.MoveTask(captured.Id, today().AddDays(1)); Refresh(); }, "subtle");
                    AutomationProperties.SetName(tomorrow, "Move to tomorrow: " + task.Text);
                    actions.Children.Add(tomorrow);
                }
                var remove = Kit.IconButton(Icons.Trash, "Delete task: " + task.Text, () => { Data.DeleteTask(captured.Id); Refresh(); });
                actions.Children.Add(remove);
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
                row.Children.Add(check);
                row.Children.Add(Col(text, 1));
                row.Children.Add(Col(actions, 2));
                var card = new Border { Child = row, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6) };
                card.Res(Border.BackgroundProperty, "Surface2Brush");
                rows.Children.Add(card);
            }
            sections.Children.Add(rows);
        }

        void Add()
        {
            var text = (input.Text ?? "").Trim();
            if (text.Length == 0) return;
            Data.AddTask(text, day.SelectedIndex == 1 ? today().AddDays(1) : today());
            input.Text = "";
            Refresh();
        }

        input.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { Add(); e.Handled = true; } };
        var add = Kit.Button("Add", Add, "primary", Icons.Plus);
        AutomationProperties.SetName(add, "Add task");
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8, Children = { input, Col(day, 1), Col(add, 2) } };
        Refresh();
        var body = new DockPanel { Height = ExtrasHeight };
        DockPanel.SetDock(top, Dock.Top);
        top.Margin = new Thickness(0, 0, 0, 14);
        body.Children.Add(top);
        body.Children.Add(new ScrollViewer { Content = sections, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        return body;
    }

    /// <summary>Sends a request to Spino as if typed in the chat.</summary>
    private void SendText(string text)
    {
        _chatInput.Text = text;
        SendTyped();
    }
}
