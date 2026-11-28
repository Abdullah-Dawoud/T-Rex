using Trex.Core;
using Trex.Core.Connections;
using Trex.Core.Runtime;

namespace Trex.Tests;

public sealed class TirexManagedInstallTests
{
    [Fact]
    public void Npm_install_is_not_ready_when_its_entry_script_is_missing()
    {
        using var box = new Sandbox("npm-entry-readiness");
        var manager = new ManagedPackages(box.Platform, new ProcessRunner(box.Platform));
        var folder = manager.Location("test-server"); Directory.CreateDirectory(folder);
        var executable = Path.Combine(folder, "node.exe"); File.WriteAllText(executable, "fixture only");
        var script = Path.Combine(folder, "1.0.0", "node_modules", "server", "index.js");
        Json.WriteFile(Path.Combine(folder, "installed.json"), new ManagedInstall("test-server", "npm", "server", "1.0.0", executable, [script], DateTimeOffset.UtcNow));
        Assert.Null(manager.Installed("test-server"));
        Directory.CreateDirectory(Path.GetDirectoryName(script)!); File.WriteAllText(script, "fixture only");
        Assert.NotNull(manager.Installed("test-server"));
    }
}
