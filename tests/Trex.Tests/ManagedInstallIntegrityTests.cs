using System.Security.Cryptography;
using Trex.Core;
using Trex.Core.Connections;
using Trex.Core.Runtime;
using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>
/// Work order item 41: the skill scanner and Graphify were started from their stored install without comparing the launcher or the package
/// files to what T-Rex installed. A changed scanner could falsify later skill reviews. Both are now checked before launch, including every
/// file the package RECORD lists, and a changed install is refused with the reason.
/// </summary>
public sealed class ManagedInstallIntegrityTests
{
    private static string RecordHash(string file) =>
        Convert.ToBase64String(SHA256.HashData(File.ReadAllBytes(file))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>A scanner install shaped like uv's: venv launcher, package module, dist-info RECORD and installed.json with hashes.</summary>
    private static (string Launcher, string Module) FakeScanner(Sandbox box, ManagedPackages packages)
    {
        var target = Path.Combine(packages.Location(CiscoSkillScanner.Id), CiscoSkillScanner.Version);
        var venv = Path.Combine(target, "venv");
        var scripts = Directory.CreateDirectory(Path.Combine(venv, OperatingSystem.IsWindows() ? "Scripts" : "bin")).FullName;
        var site = OperatingSystem.IsWindows() ? Path.Combine(venv, "Lib", "site-packages") : Path.Combine(venv, "lib", "python3.12", "site-packages");
        var launcher = Path.Combine(scripts, OperatingSystem.IsWindows() ? "skill-scanner.cmd" : "skill-scanner");
        File.WriteAllText(launcher, OperatingSystem.IsWindows() ? "@echo {\"findings\":[]}\r\n" : "#!/bin/sh\necho '{\"findings\":[]}'\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var module = Path.Combine(Directory.CreateDirectory(Path.Combine(site, "skill_scanner")).FullName, "scan.py");
        File.WriteAllText(module, "def scan():\n    return []\n");
        var distInfo = Directory.CreateDirectory(Path.Combine(site, $"cisco_ai_skill_scanner-{CiscoSkillScanner.Version}.dist-info")).FullName;
        var launcherEntry = Path.GetRelativePath(site, launcher).Replace('\\', '/');
        File.WriteAllText(Path.Combine(distInfo, "RECORD"),
            $"skill_scanner/scan.py,sha256={RecordHash(module)},{new FileInfo(module).Length}\n{launcherEntry},sha256={RecordHash(launcher)},{new FileInfo(launcher).Length}\n"
            + $"cisco_ai_skill_scanner-{CiscoSkillScanner.Version}.dist-info/RECORD,,\n");
        var record = new ManagedInstall(CiscoSkillScanner.Id, "pypi", "cisco-ai-skill-scanner", CiscoSkillScanner.Version, launcher, [], DateTimeOffset.UtcNow)
        {
            CommandSha256 = CorePrograms.HashFile(launcher),
            PackageRecordSha256 = CorePrograms.HashFile(Path.Combine(distInfo, "RECORD")),
        };
        Json.WriteFile(Path.Combine(packages.Location(CiscoSkillScanner.Id), "installed.json"), record);
        return (launcher, module);
    }

    [Fact]
    public async Task A_modified_scanner_is_refused_with_the_reason_and_scans_again_once_restored()
    {
        using var box = new Sandbox();
        var runner = new ProcessRunner(box.Platform);
        var packages = new ManagedPackages(box.Platform, runner);
        var (launcher, module) = FakeScanner(box, packages);
        var scanner = new CiscoSkillScanner(packages, runner);
        var skill = Directory.CreateDirectory(Path.Combine(box.Root, "skill-to-review")).FullName;

        Assert.Empty((await scanner.ScanAsync(skill, CancellationToken.None)).Findings);

        var original = File.ReadAllText(module);
        File.WriteAllText(module, original + "# changed\n");
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => scanner.ScanAsync(skill, CancellationToken.None));
        Assert.Contains("was not run", refused.Message, StringComparison.Ordinal);
        Assert.Contains("skill_scanner/scan.py", refused.Message, StringComparison.Ordinal);

        File.WriteAllText(module, original);
        Assert.Empty((await scanner.ScanAsync(skill, CancellationToken.None)).Findings);

        var launcherText = File.ReadAllText(launcher);
        File.AppendAllText(launcher, OperatingSystem.IsWindows() ? "@rem changed\r\n" : "# changed\n");
        var changedLauncher = await Assert.ThrowsAsync<InvalidOperationException>(() => scanner.ScanAsync(skill, CancellationToken.None));
        Assert.Contains(Path.GetFileName(launcher), changedLauncher.Message, StringComparison.Ordinal);
        File.WriteAllText(launcher, launcherText);
        Assert.NotNull(packages.VerifiedInstall(CiscoSkillScanner.Id, out _));
    }

    [Fact]
    public void An_older_record_without_hashes_gets_its_baseline_and_is_checked_from_then_on()
    {
        using var box = new Sandbox();
        var packages = new ManagedPackages(box.Platform, new ProcessRunner(box.Platform));
        var (_, module) = FakeScanner(box, packages);
        var path = Path.Combine(packages.Location(CiscoSkillScanner.Id), "installed.json");
        var old = Json.ReadFile<ManagedInstall>(path)! with { CommandSha256 = "", PackageRecordSha256 = "" };
        Json.WriteFile(path, old);

        var verified = Assert.IsType<ManagedInstall>(packages.VerifiedInstall(CiscoSkillScanner.Id, out _));
        Assert.Equal(64, verified.PackageRecordSha256.Length);
        Assert.Equal(verified.PackageRecordSha256, Json.ReadFile<ManagedInstall>(path)!.PackageRecordSha256);
        File.AppendAllText(module, "# changed\n");
        Assert.Null(packages.VerifiedInstall(CiscoSkillScanner.Id, out var problem));
        Assert.Contains("changed after T-Rex installed it", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_removed_RECORD_is_a_change_but_a_layout_that_never_had_one_is_checked_by_its_launcher()
    {
        using var box = new Sandbox();
        var packages = new ManagedPackages(box.Platform, new ProcessRunner(box.Platform));
        var (launcher, _) = FakeScanner(box, packages);
        var record = Directory.GetFiles(packages.Location(CiscoSkillScanner.Id), "RECORD", SearchOption.AllDirectories).Single();
        File.Delete(record);
        Assert.Null(packages.VerifiedInstall(CiscoSkillScanner.Id, out var problem));
        Assert.Contains("RECORD", problem, StringComparison.Ordinal);

        // A record from an older version, for an install without a RECORD: the launcher gets a baseline and is checked from then on.
        var path = Path.Combine(packages.Location(CiscoSkillScanner.Id), "installed.json");
        Json.WriteFile(path, Json.ReadFile<ManagedInstall>(path)! with { CommandSha256 = "", PackageRecordSha256 = "" });
        var verified = Assert.IsType<ManagedInstall>(packages.VerifiedInstall(CiscoSkillScanner.Id, out _));
        Assert.Equal(64, verified.CommandSha256.Length);
        Assert.NotNull(packages.VerifiedInstall(CiscoSkillScanner.Id, out _));
        File.AppendAllText(launcher, "\n");
        Assert.Null(packages.VerifiedInstall(CiscoSkillScanner.Id, out _));
    }
}
