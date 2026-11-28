using System.Diagnostics;
using System.Text.Json;
using Trex.Core.Skills;
using Xunit.Abstractions;

namespace Trex.Tests;

public sealed class TrexSkillPerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Measure_offline_discovery_install_supply_and_recovery()
    {
        using var box = new Sandbox("skill-performance");
        var manager = new SkillManager(box.Platform);
        manager.Catalog(); // Exclude first JIT pass from repeated discovery measurements.
        var samples = new List<double>();
        for (var i = 0; i < 20; i++)
        {
            var clock = Stopwatch.StartNew();
            Assert.Contains(manager.Catalog().Skills, skill => SkillManager.MatchesSearch(skill, "debug"));
            samples.Add(clock.Elapsed.TotalMilliseconds);
        }
        var manifest = manager.Catalog().Skills.Single(skill => skill.Id == "tirex-software-workflow");
        var timer = Stopwatch.StartNew();
        var installed = await manager.InstallAsync(manifest, new Dictionary<SkillPermission, PermissionChoice> { [SkillPermission.ReadFiles] = PermissionChoice.AlwaysAllow }, null, default);
        var installMs = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        Assert.Single(manager.ForRequest(null).Instructions);
        var supplyMs = timer.Elapsed.TotalMilliseconds;
        await manager.InstallAsync(manifest, installed.PermissionChoices, null, default);
        timer.Restart();
        manager.Rollback(installed.Id);
        var recoveryMs = timer.Elapsed.TotalMilliseconds;
        var record = new
        {
            measurement = "Local offline packages; no provider/network execution; one-machine timings, no baseline improvement claim",
            discoverySamples = samples.Count, discoveryMedianMs = samples.Order().ElementAt(samples.Count / 2),
            installMs, supplyWithIntegrityMs = supplyMs, recoveryMs,
            installedBytes = Directory.EnumerateFiles(installed.Folder, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length),
        };
        output.WriteLine(JsonSerializer.Serialize(record));
    }
}
