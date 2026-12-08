using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Desktop;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 145: a failed model refresh threw the provider's own words into a five second toast, and the picker read
/// "Refresh failed". The words stay in the picker's line, which wraps instead of clipping, with a next step beside it.
/// </summary>
public sealed class ModelRefreshFailureTests
{
    [Fact]
    public void A_failed_status_carries_the_providers_own_words()
    {
        var message = "The provider said: 401 Unauthorized for this key.";
        var text = ModelPicker.StatusText(ModelDiscovery.Failed(message), loading: false, auth: null, customProvider: true);
        Assert.Contains("Refresh failed", text, StringComparison.Ordinal);
        Assert.Contains(message, text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task The_status_line_wraps_and_the_next_step_sits_beside_it()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-picker-failure-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(root));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var adapter = Assert.IsType<AntigravityAdapter>(core.Registry.Get("antigravity"));
        var cache = ModelDiscovery.From([new() { Id = "sample-flash-high", DisplayName = "Sample Flash (High)" }], "agy models", "");
        Json.WriteFile(Path.Combine(core.Platform.Paths.CacheRoot, "models", adapter.Id + ".json"), cache);

        var workspace = new Workspace(core);
        var main = new MainWindow(workspace);
        main.Show();
        try
        {
            var dialog = ModelPicker.ShowAsync(main, workspace, [adapter], null);
            main.UpdateLayout();
            var status = main.Dialogs.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(block => (block.Text ?? "").Contains("Last checked catalog", StringComparison.Ordinal));
            Assert.NotNull(status);
            Assert.Equal(TextWrapping.Wrap, status!.TextWrapping);

            var tryAgain = main.Dialogs.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => AutomationProperties.GetName(button) == "Try again");
            Assert.NotNull(tryAgain);
            Assert.False(tryAgain!.IsVisible, "Try again belongs on a failed refresh, not on a good one.");
            main.Dialogs.Close(0);
            await dialog;
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
