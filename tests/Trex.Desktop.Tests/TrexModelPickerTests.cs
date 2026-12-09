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
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexModelPickerTests
{
    [AvaloniaFact]
    public void Ordinary_agent_catalog_hides_standalone_models_adapter_but_keeps_gemini_and_advanced_providers()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-model-picker-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.Settings.Providers.Add(new() { Id = "saved-endpoint", Name = "Saved endpoint", BaseUrl = "http://127.0.0.1:1234/v1", Local = true });
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            var page = main.Page<AgentsPage>("agents");
            var text = page.View.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.DoesNotContain("T-Rex Models", text);
            Assert.Contains(text, value => value.Contains("Gemini CLI", StringComparison.Ordinal));
            Assert.Contains(text, value => value.Contains("Custom AI endpoints", StringComparison.Ordinal));
            Assert.Contains(text, value => value.Contains("Saved endpoint", StringComparison.Ordinal));
            Assert.Contains(core.Settings.Providers, provider => provider.Id == "saved-endpoint");
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task Composer_model_control_combines_selection_provider_refresh_and_loading_actions()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-integrated-model-picker-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var adapter = new SlowModelAdapter(core.Platform);
        var adapters = (List<IAgentAdapter>)core.Registry.Adapters;
        adapters.Clear(); adapters.Add(adapter);
        core.Settings.EnabledAgents.Add(adapter.Id);
        core.Settings.AgentOptions[adapter.Id] = new AgentOptions { Model = "model-a", CustomModel = true };
        var modelCache = Path.Combine(core.Platform.Paths.CacheRoot, "models", adapter.Id + ".json");
        Json.WriteFile(modelCache, ModelDiscovery.From([new ModelInfo { Id = "model-a" }, new ModelInfo { Id = "model-b" }], "Fixture", ""));
        _ = core.Models.Cached(adapter.Id);
        var workspace = new Workspace(core);
        var main = new MainWindow(workspace);
        var page = main.Page<HomePage>("home");
        main.Show();
        try
        {
            var modelButton = Assert.Single(page.View.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Models");
            // Model refresh lives once, in the Agents header above the cards, not in the composer's model control.
            var agentsRefresh = Assert.Single(page.View.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Refresh models");
            Assert.DoesNotContain(modelButton.GetVisualDescendants().OfType<Button>(), button => ReferenceEquals(button, agentsRefresh));
            Assert.Equal("Refresh models", ToolTip.GetTip(agentsRefresh));
            // The pill carries the short form; the provider and the effort stay in the tooltip, so the pill shortens
            // instead of being cut mid-word.
            Assert.Contains(modelButton.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("model-a", StringComparison.Ordinal) == true);
            Assert.DoesNotContain(modelButton.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("· Fixture adapter", StringComparison.Ordinal) == true);
            Assert.Contains("model-a · Fixture adapter", ToolTip.GetTip(modelButton) as string ?? "");
            modelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(main.Dialogs.IsOpen);
            main.UpdateLayout();
            var modelList = Assert.Single(main.Dialogs.GetVisualDescendants().OfType<ListBox>(),
                control => AutomationProperties.GetName(control) == "Model");
            var search = Assert.Single(main.Dialogs.GetVisualDescendants().OfType<TextBox>(),
                control => AutomationProperties.GetName(control) == "Search models");
            search.Text = "model-b";
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            modelList.SelectedItem = Assert.Single(modelList.Items.Cast<object>());
            Assert.Equal("model-a", workspace.Settings.AgentOptions[adapter.Id].Model);
            main.Dialogs.Close(0);
            await Task.Yield();
            // Choosing a model in the picker applies to this chat only; the saved (every chat) model changes only with the star.
            Assert.Equal("model-b", workspace.ChatModels[adapter.Id]);
            Assert.Equal("model-a", workspace.Settings.AgentOptions[adapter.Id].Model);

            modelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout();
            var refresh = Assert.Single(main.Dialogs.GetVisualDescendants().OfType<Button>(),
                control => AutomationProperties.GetName(control) == "Refresh models");
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await adapter.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var pending = workspace.RefreshModelsAsync(adapter.Id);
            Assert.Equal("Cancel model refresh", AutomationProperties.GetName(refresh));
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(ModelDiscoveryStatus.Failed, result!.Status);
            Assert.True(result.IsLastKnown);
            Assert.Equal(2, result.Models.Count);
            Assert.Contains("cancelled", result.Message, StringComparison.OrdinalIgnoreCase);
            main.Dialogs.Close(1);
        }
        finally
        {
            adapter.Complete.TrySetResult(ModelDiscovery.Unavailable("Released after integrated model control test."));
            await Task.Delay(50);
            main.Close(); workspace.Shutdown();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [AvaloniaFact]
    public async Task Antigravity_lists_one_model_per_family_and_pins_the_selected_effort_variant()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-variant-picker-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var adapter = Assert.IsType<AntigravityAdapter>(core.Registry.Get("antigravity"));
        var saved = new AgentOptions { Model = "sample-flash-low" };
        saved.SetEffort("", saved.Model, "high");
        core.Settings.AgentOptions[adapter.Id] = saved;
        var cache = ModelDiscovery.From(
        [
            new() { Id = "sample-flash-high", DisplayName = "Sample Flash (High)" },
            new() { Id = "sample-flash-low", DisplayName = "Sample Flash (Low)" },
            new() { Id = "sample-other-medium", DisplayName = "Sample Other (Medium)" },
        ], "agy models", "");
        Json.WriteFile(Path.Combine(core.Platform.Paths.CacheRoot, "models", adapter.Id + ".json"), cache);
        Assert.True(core.Models.Cached(adapter.Id)!.IsCached);
        Assert.Contains("Last checked catalog", ModelPicker.StatusText(core.Models.Cached(adapter.Id), false), StringComparison.Ordinal);
        core.Models.RecordFailure(adapter.Id, "Fixture offline");
        var workspace = new Workspace(core);
        var main = new MainWindow(workspace);
        main.Show();
        try
        {
            var dialog = ModelPicker.ShowAsync(main, workspace, [adapter], null);
            main.UpdateLayout();
            var models = Assert.Single(main.Dialogs.GetVisualDescendants().OfType<ListBox>());
            Assert.Equal(["Auto", "Sample Flash", "Sample Other"], models.Items.Select(item => item?.ToString()));
            Assert.Equal("Sample Flash", models.SelectedItem?.ToString());
            ComboBox Effort() => Assert.Single(main.Dialogs.GetVisualDescendants().OfType<ComboBox>(),
                control => AutomationProperties.GetName(control) == "Reasoning effort");
            Assert.Equal(["Low", "High"], Effort().Items.Select(item => item?.ToString()));
            Assert.Equal("High", Effort().SelectedItem);
            models.SelectedIndex = 2;
            main.UpdateLayout();
            Assert.Equal("Medium", Assert.Single(Effort().Items));
            models.SelectedIndex = 1;
            main.UpdateLayout();
            Effort().SelectedItem = "Low";
            main.UpdateLayout();
            Effort().SelectedItem = "High";
            main.UpdateLayout();
            Assert.Equal("sample-flash-low", workspace.Settings.AgentOptions[adapter.Id].Model);
            main.Dialogs.Close(0);
            await dialog;
            var restored = core.SettingsStore.Load().AgentOptions[adapter.Id];
            Assert.Equal("sample-flash-high", workspace.ChatModels[adapter.Id]); // chosen for this chat only
            Assert.Equal("high", restored.GetEffort("", "sample-flash-high"));
        }
        finally
        {
            main.Close(); workspace.Shutdown();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private sealed class SlowModelAdapter(IPlatformService platform) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<ModelDiscovery> Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override string Id => "integrated-model-picker-fixture";
        public override string Name => "Fixture model agent";
        public override string Provider => "Fixture adapter";
        public override string Description => "Fixture for the integrated model menu.";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>();
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "In-process fixture";
        public override AgentDetection Detect(IPlatformService _) => new() { Id = Id, Name = Name, Status = AgentStatus.Supported, Path = "fixture" };
        public override Task<ModelDiscovery> GetModelsAsync(AgentDetection _, CancellationToken cancellationToken)
        {
            Started.TrySetResult(true);
            return Complete.Task;
        }
        public override Task<AgentRunResult> RunAsync(AgentDetection _, AgentInvocation __, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "fixture" });
    }
}
