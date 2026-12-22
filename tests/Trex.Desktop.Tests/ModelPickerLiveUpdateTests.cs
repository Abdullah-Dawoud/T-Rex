using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Settings;
using Trex.Desktop.Pages;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class ModelPickerLiveUpdateTests
{
    [AvaloniaFact]
    public async Task An_open_picker_shows_the_saved_list_at_once_and_takes_the_new_one_in_place()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-picker-live-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var adapter = new WaitingAdapter(core.Platform);
        var adapters = (List<IAgentAdapter>)core.Registry.Adapters;
        adapters.Clear(); adapters.Add(adapter);
        core.Settings.AgentOptions[adapter.Id] = new AgentOptions { Model = "withdrawn" };
        var old = ModelDiscovery.From([new() { Id = "opus", ResolvedId = "claude-opus-5-5", DisplayName = "Opus 5.5" }, new() { Id = "withdrawn", DisplayName = "Withdrawn 1" }], "fixture", "");
        Json.WriteFile(Path.Combine(core.Platform.Paths.CacheRoot, "models", adapter.Id + ".json"), old with { RetrievedAt = DateTimeOffset.UtcNow.AddMinutes(-20) });
        var workspace = new Workspace(core);
        var main = new MainWindow(workspace);
        try
        {
            var dialog = ModelPicker.ShowAsync(main, workspace, [adapter], null);
            main.Show();
            main.UpdateLayout();
            var list = Assert.Single(main.Dialogs.GetVisualDescendants().OfType<ListBox>(), control => AutomationProperties.GetName(control) == "Model");
            string[] Rows() => list.Items.Select(item => item?.ToString() ?? "").ToArray();
            bool Says(string text) => main.Dialogs.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsVisible && block.Text?.Contains(text, StringComparison.Ordinal) == true);

            // Twenty minutes old: shown at once while the agent is asked again.
            Assert.Equal(["Auto", "Opus 5.5 (opus)", "Withdrawn 1 (withdrawn)"], Rows());
            await adapter.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(Says("checking for newer ones"));

            adapter.Complete.TrySetResult(ModelDiscovery.From([new() { Id = "opus", ResolvedId = "claude-opus-5-6", DisplayName = "Opus 5.6" },
                new() { Id = "claude-opus-5-5", DisplayName = "Opus 5.5" }], "fixture", "") with { Notice = "" });
            for (var wait = 0; wait < 100 && !Rows().Contains("Opus 5.6 (opus)"); wait++) await Task.Delay(20);
            main.UpdateLayout();
            // The chosen model that is gone stays chosen, and the person is told; nothing is chosen for them.
            Assert.Equal(["Auto", "withdrawn", "Opus 5.6 (opus)", "Opus 5.5 (claude-opus-5-5)"], Rows());
            Assert.Equal("withdrawn", list.SelectedItem?.ToString());
            Assert.True(Says("no longer offers withdrawn"));
            Assert.Single(list.GetVisualDescendants().OfType<Border>(), border => AutomationProperties.GetName(border) == "New");
            Assert.Equal("withdrawn", workspace.Settings.AgentOptions[adapter.Id].Model);

            // The rows are kept while nothing about them changes.
            var source = list.ItemsSource;
            await workspace.RefreshStaleModelsAsync();
            Assert.Same(source, list.ItemsSource);
            Assert.Equal(1, adapter.Asked);
            main.Dialogs.Close(1);
            await dialog;
        }
        finally
        {
            adapter.Complete.TrySetResult(ModelDiscovery.Unavailable("Test ended."));
            await Task.Delay(50);
            main.Close(); workspace.Shutdown();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void The_exact_id_behind_an_alias_is_found_by_search()
    {
        ModelInfo[] models = [new() { Id = "opus", ResolvedId = "claude-opus-5-6", DisplayName = "Opus 5.6" }, new() { Id = "haiku", DisplayName = "Haiku 5.5" }];
        Assert.Equal("opus", Assert.Single(ModelPicker.FilterModels(models, "", "claude-opus-5-6")).Id);
    }

    private sealed class WaitingAdapter(IPlatformService platform) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<ModelDiscovery> Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Asked { get; private set; }
        public override string Id => "live-picker-fixture";
        public override string Name => "Fixture agent";
        public override string Provider => "Fixture";
        public override string Description => "Answers its model list when the test says so.";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>();
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "In-process fixture";
        public override AgentDetection Detect(IPlatformService _) => new() { Id = Id, Name = Name, Status = AgentStatus.Supported, Path = "fixture" };
        public override Task<ModelDiscovery> GetModelsAsync(AgentDetection _, CancellationToken cancellationToken)
        {
            Asked++;
            Started.TrySetResult(true);
            return Complete.Task;
        }
        public override Task<AgentRunResult> RunAsync(AgentDetection _, AgentInvocation __, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "fixture" });
    }
}
