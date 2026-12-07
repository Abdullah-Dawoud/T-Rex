using Avalonia.Headless.XUnit;
using Xunit;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

// Work order item 155: in safe mode, Install returned at once and said nothing.
public sealed class SafeModeInstallTests
{
    [AvaloniaFact]
    public async Task Install_in_safe_mode_installs_nothing_and_explains_how_to_leave_safe_mode()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-safe-install-" + Guid.NewGuid().ToString("N"))), safeMode: true);
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        try
        {
            Assert.False(await new ConnectWizard(main).InstallDependencyAsync("node", null));
            Assert.Contains("safe mode", ConnectWizard.SafeModeInstallText);
            Assert.Contains("Restart normally", ConnectWizard.SafeModeInstallText);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
