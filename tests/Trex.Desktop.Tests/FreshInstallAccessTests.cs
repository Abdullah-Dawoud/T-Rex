using Avalonia.Headless.XUnit;
using Trex.Core;
using Trex.Core.Platform;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// What a brand-new install may do before its owner has chosen anything. A first run that already runs agents at full access, with
/// their own sandboxes off, is not a default anyone agreed to.
/// </summary>
public sealed class FreshInstallAccessTests
{
    [AvaloniaFact]
    public void A_new_install_does_not_start_in_full_access()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-fresh-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "profile")));
        core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null);
        try
        {
            var project = Path.Combine(root, "trex-demo");
            Directory.CreateDirectory(project);
            workspace.OpenProject(project);

            Assert.False(workspace.FullAccessActive);
            Assert.True(workspace.NeedsTrustDecision);
        }
        finally { workspace.Shutdown(); }
    }
}
