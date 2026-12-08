using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 25: the installing dialog offered Close while the install was still running, so the only control on it
/// read like a way out of a state the person was in and did nothing. The installer already accepted a token, so the
/// button is a real stop now.
/// </summary>
public sealed class InstallingDialogTests
{
    [Fact]
    public void The_installing_dialog_stops_the_install_for_real()
    {
        var wizard = Read("Pages", "ConnectWizard.cs");
        Assert.Contains("Kit.Column(12, step.View()), [\"Stop\"]", wizard);
        Assert.Contains("install.Cancel()", wizard);
        Assert.Contains("InstallAsync(toolId, progress, cancel)", wizard);
        Assert.DoesNotContain("step.View()), [\"Close\"]", wizard);
    }

    [Fact]
    public void The_install_still_has_its_progress_line_and_no_fake_cancel()
    {
        var wizard = Read("Pages", "ConnectWizard.cs");
        Assert.Contains("step.Set(null, text + \"...\")", wizard);
        // Cancelling says nothing was changed, and the person hears it outside the dialog they just closed.
        Assert.Contains("Installation cancelled. Nothing was changed.", wizard);
        Assert.Contains("window.Toast(\"Install cancelled\"", wizard);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
