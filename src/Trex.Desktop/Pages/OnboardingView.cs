using Trex.Core.Agents;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Trex.Desktop.Pages;

/// <summary>Five optional steps: project, AI, tools/history, then a first request.</summary>
public sealed class OnboardingView : UserControl
{
    private readonly MainWindow _window;
    private readonly Action _done;
    private readonly ContentControl _body = new();
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly HashSet<string> _chosenAgents;
    private bool _waitingForScan;
    private bool _slowScan;
    private DispatcherTimer? _scanWatch;
    private bool _finished;
    private int _step;
    private const int Steps = 5;
    private Workspace Workspace => _window.Workspace;

    public OnboardingView(MainWindow window, Action done)
    {
        _window = window;
        _done = done;
        _chosenAgents = new(Workspace.Settings.EnabledAgents, StringComparer.OrdinalIgnoreCase);
        var skip = Kit.Button("Skip all setup", Finish, "link");
        skip.HorizontalAlignment = HorizontalAlignment.Right;
        Content = new ScrollViewer
        {
            Content = new Border
            {
                MaxWidth = 720, Margin = new Thickness(24), VerticalAlignment = VerticalAlignment.Center,
                Child = Kit.Column(20, skip, _dots, Kit.Card(_body, 32)),
            },
        };
        Workspace.ScanChanged += OnScanChanged;
        DetachedFromVisualTree += (_, _) => Workspace.ScanChanged -= OnScanChanged;
        Show();
    }

    private void OnScanChanged()
    {
        // Later auth/discovery events must not replace focused agent choices.
        if (!_finished && _step == 2 && _waitingForScan && !Workspace.Scanning) Show();
    }

    private void Go(int step) { _step = Math.Clamp(step, 0, Steps - 1); Show(); }

    /// <summary>Skipping a step must not throw away what the reader already ticked in it.</summary>
    private void SkipStep()
    {
        if (_step == 2) SaveAgentChoices();
        Go(_step + 1);
    }

    private void SaveAgentChoices()
    {
        Workspace.Settings.EnabledAgents = _chosenAgents.ToList();
        Workspace.SaveSettings();
    }

    private void Show()
    {
        StopScanWatch();
        _dots.Children.Clear();
        for (var index = 0; index < Steps; index++)
        {
            var dot = new Border { Width = index == _step ? 22 : 8, Height = 8, CornerRadius = new CornerRadius(4) };
            dot.Res(Border.BackgroundProperty, index <= _step ? "AccentBrush" : "BorderStrongBrush");
            _dots.Children.Add(dot);
        }
        AutomationProperties.SetName(_dots, $"Step {_step + 1} of {Steps}");
        _waitingForScan = false;
        _body.Content = _step switch
        {
            0 => Welcome(), 1 => ChooseProject(), 2 => ChooseAgents(), 3 => OptionalSetup(), _ => Ready(),
        };
    }

    private Control Nav(string next, Action? onNext = null, bool canGoBack = true, bool skip = false, string? blockedReason = null)
    {
        var nextButton = Kit.Button(next, onNext ?? (() => Go(_step + 1)), _slowScan && skip ? "subtle" : "primary");
        if (blockedReason is not null)
        {
            nextButton.IsEnabled = false;
            // A tooltip on a disabled control is silent unless it is told to show there.
            ToolTip.SetShowOnDisabled(nextButton, true);
            ToolTip.SetTip(nextButton, blockedReason);
        }
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 12, 0, 0) };
        if (canGoBack) row.Children.Add(Kit.Button("Back", () => Go(_step - 1), "subtle"));
        var actions = Kit.Row(8, skip ? Kit.Button("Skip this step", SkipStep, _slowScan ? "primary" : "subtle") : null, nextButton);
        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        return row;
    }

    /// <summary>The optional first task on the last step, in words a non-technical reader can act on.</summary>
    internal const string FirstTaskRequest = "Look through the folder I open. Explain how it is organized and how it gets checked. Don't change any files.";

    private Control Welcome() => Kit.Column(16,
        new BrandMark(72) { HorizontalAlignment = HorizontalAlignment.Left },
        Kit.Text("Welcome to T-Rex", "display"),
        Kit.Text("A shared workspace for you and your AI agents.", "subtitle"),
        Kit.Text("Start with a useful question. Projects, agents and tools can be connected when you need them.", "body"),
        Nav("Get started", () => Go(1), canGoBack: false));

    private Control ChooseProject() => Kit.Column(16,
        Kit.Text("Choose a project", "title"),
        Kit.Text("Keep tasks, source files and project memory together. You can also start a conversation without a project.", "small"),
        Kit.Text(Workspace.Project is { } project ? "Current project: " + project.Path : "No project selected", "body"),
        Kit.Button("Open project folder...", () => _ = PickProjectAsync(), "subtle", Icons.Folder),
        Nav("Continue", skip: true));

    private async Task PickProjectAsync()
    {
        await _window.PickProjectAsync();
        if (!_finished && _step == 1) Show();
    }

    /// <summary>
    /// The AI step only continues once the background check has finished: continuing mid-scan saved an empty
    /// agent list, so the reader never learned whether anything had been found.
    /// </summary>
    internal static bool AgentStepCanContinue(bool scanning, DiscoveryResult? scan) => !scanning && scan is not null;

    /// <summary>A check that hangs must not lock the step: after a while the reader is told and offered the way past it.</summary>
    private void StartScanWatch()
    {
        StopScanWatch();
        _scanWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _scanWatch.Tick += (_, _) =>
        {
            StopScanWatch();
            if (_finished || _step != 2 || !_waitingForScan) return;
            _slowScan = true;
            Show();
        };
        _scanWatch.Start();
    }

    private void StopScanWatch()
    {
        _scanWatch?.Stop();
        _scanWatch = null;
    }

    private Control ChooseAgents()
    {
        var list = Kit.Column(8);
        var canContinue = AgentStepCanContinue(Workspace.Scanning, Workspace.Scan);
        if (!canContinue)
        {
            _waitingForScan = true;
            StartScanWatch();
            list.Children.Add(Kit.Text("Check known install locations for available AI agents. Your history and private files are not scanned.", "small"));
            if (Workspace.Scanning) list.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4 });
            else list.Children.Add(Kit.Button("Find installed agents", () =>
            {
                _ = Workspace.ScanAsync();
                if (!_finished && _step == 2 && _waitingForScan) Show();
            }, "subtle"));
        }
        else
        {
            var ready = Workspace.Scan.Agents.Where(item => item.HasAdapter && item.Status is AgentStatus.Supported or AgentStatus.Available).ToList();
            foreach (var item in ready)
            {
                var adapter = Workspace.Core.Registry.Get(item.Id);
                if (adapter is null) continue;
                var box = new CheckBox
                {
                    IsChecked = _chosenAgents.Contains(item.Id),
                    Content = Kit.Column(2, Kit.Text(item.Name, "body"), Kit.Text(adapter.Description + " Data goes to: " + adapter.DataDestination(null) + ".", "caption")),
                };
                box.IsCheckedChanged += (_, _) => { if (box.IsChecked == true) _chosenAgents.Add(item.Id); else _chosenAgents.Remove(item.Id); };
                AutomationProperties.SetName(box, item.Name);
                list.Children.Add(box);
            }
            if (ready.Count == 0) list.Children.Add(Kit.Text("Checked this computer and found no AI agents. You can connect one later in AI Team.", "small"));
        }
        if (!canContinue)
        {
            list.Children.Add(Kit.Text(_slowScan ? "This is taking longer than usual. You can skip this step and connect an AI later." : "Continue unlocks when this check finishes.", "caption"));
            if (_slowScan) list.Children.Add(Kit.Button("Find installed agents", () => { _ = Workspace.ScanAsync(); }, "subtle"));
        }
        return Kit.Column(16,
            Kit.Text("Connect AI", "title"),
            Kit.Text("Choose agents already on this computer. Nothing is installed and no sign-in starts automatically.", "small"), list,
            Nav("Continue", () =>
            {
                SaveAgentChoices();
                Go(3);
            }, skip: true, blockedReason: canContinue ? null : "The check for installed AI agents is still running."));
    }

    private Control OptionalSetup() => Kit.Column(16,
        Kit.Text("Add tools and history", "title"),
        Kit.Text("Optional. Connect tools when a task needs them, or import an AI history file you own. T-Rex never reads private AI histories automatically.", "small"),
        Kit.Button("Add tools", () => FinishAt("connections"), "subtle", Icons.Tool),
        Kit.Button("Import AI history", () => FinishAt("memory"), "subtle", Icons.History),
        Nav("Continue", skip: true));

    private Control Ready() => Kit.Column(16,
        Kit.Text("Ready to ask T-Rex", "display"),
        Kit.Text("Describe what you want to do. T-Rex helps plan the work, coordinates your selected agents and shows their results.", "subtitle"),
        Kit.Text("You stay in control of permissions, project files and memory. Setup remains available in Projects, AI Team, Tools and Memory.", "small"),
        FirstTaskLink(),
        Nav("Ask T-Rex", Finish));

    /// <summary>The first task looks through a folder, so it is offered only once a project is open.</summary>
    private Control FirstTaskLink()
    {
        var link = Kit.Button("Start with a first task", () => PrepareFirstTask(FirstTaskRequest), "link");
        if (Workspace.Project is not null) return link;
        link.IsEnabled = false;
        ToolTip.SetShowOnDisabled(link, true);
        ToolTip.SetTip(link, "Open a project first.");
        return Kit.Column(4, link, Kit.Text("Open a project first.", "small", "Text2Brush"));
    }

    private void PrepareFirstTask(string request)
    {
        Workspace.SaveDraft(request);
        Workspace.SaveState();
        Finish();
        _window.Navigate("home");
        _window.Page<HomePage>("home").FocusComposer();
    }

    private void FinishAt(string page) { Finish(); _window.Navigate(page); }

    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        StopScanWatch();
        Workspace.ScanChanged -= OnScanChanged;
        Workspace.Settings.FirstRunComplete = true;
        Workspace.SaveSettings();
        _done();
    }
}
