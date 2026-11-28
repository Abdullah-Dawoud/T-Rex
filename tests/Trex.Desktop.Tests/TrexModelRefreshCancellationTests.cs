using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexModelRefreshCancellationTests
{
    [Fact]
    public async Task Cancelling_noncooperative_model_discovery_returns_terminal_cached_failure()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-model-refresh-cancel-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.CheckForUpdates = false;
        var adapter = new SlowModelAdapter(core.Platform);
        var adapters = (List<IAgentAdapter>)core.Registry.Adapters;
        adapters.Clear(); adapters.Add(adapter);
        var workspace = new Workspace(core);
        try
        {
            var refresh = workspace.RefreshModelsAsync(adapter.Id);
            var repeatedClick = workspace.RefreshModelsAsync(adapter.Id);
            Assert.Same(refresh, repeatedClick);
            await adapter.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(1, adapter.DiscoveryCalls);
            Assert.True(workspace.IsRefreshingModels(adapter.Id));
            workspace.CancelModelRefresh(adapter.Id);

            var result = await refresh.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(ModelDiscoveryStatus.Failed, result!.Status);
            Assert.Contains("cancelled", result.Message.ToLowerInvariant());
            Assert.False(workspace.IsRefreshingModels(adapter.Id));
            Assert.Equal(ModelDiscoveryStatus.Failed, core.Models.Cached(adapter.Id)!.Status);

            // A discovery implementation that ignored cancellation must not overwrite the terminal state later.
            adapter.Complete.TrySetResult(ModelDiscovery.From([new ModelInfo { Id = "late-model" }], "fixture", ""));
            await Task.Delay(100);
            Assert.Equal(ModelDiscoveryStatus.Failed, core.Models.Cached(adapter.Id)!.Status);
        }
        finally
        {
            adapter.Complete.TrySetResult(ModelDiscovery.Unavailable("Released after cancellation test."));
            await Task.Delay(50);
            workspace.Shutdown();
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private sealed class SlowModelAdapter(IPlatformService platform) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<ModelDiscovery> Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int DiscoveryCalls { get; private set; }
        public override string Id => "slow-model-fixture";
        public override string Name => "Slow model fixture";
        public override string Provider => "Fixture";
        public override string Description => "Noncooperative model discovery fixture.";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability>();
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override string DataDestination(string? model) => "In-process fixture";
        public override AgentDetection Detect(IPlatformService _) => new() { Id = Id, Name = Name, Status = AgentStatus.Supported, Path = "fixture" };
        public override Task<ModelDiscovery> GetModelsAsync(AgentDetection _, CancellationToken cancellationToken)
        {
            DiscoveryCalls++;
            Started.TrySetResult(true);
            return Complete.Task; // Deliberately ignores cancellation to exercise the outer time bound.
        }
        public override Task<AgentRunResult> RunAsync(AgentDetection _, AgentInvocation __, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentRunResult { Outcome = RunOutcome.Ok, Text = "fixture" });
    }
}
