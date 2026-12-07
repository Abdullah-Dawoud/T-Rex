using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// Item 163: the Tools hub coloured a card red when its status text contained
/// "failed" or "repair". The state now travels as a value.
/// </summary>
public class CapabilityFailedStateTests
{
    [Fact]
    public void A_skill_that_needs_repair_is_marked_failed_and_a_healthy_one_is_not()
    {
        using var sandbox = new Sandbox("capability-failed");
        var core = sandbox.Core();
        var ids = new List<string>();
        foreach (var name in new[] { "healthy-fixture", "damaged-fixture" })
        {
            var folder = Path.Combine(sandbox.Root, name);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "SKILL.md"), $"---\nname: {name}\ndescription: Failed state fixture.\n---\nRead evidence.");
            ids.Add(core.Skills.AddFromFolder(folder).Id);
        }
        File.WriteAllText(Path.Combine(sandbox.Platform.Paths.Skills, ids[1], "extra.md"), "added after install");

        var entries = CapabilityHub.Build(core, [], [], null, false, useProfileTeam: false);
        var rows = ToolsCatalog.Build(core, entries, null);

        Assert.False(entries.Single(entry => entry.Id == ids[0]).Failed);
        var damaged = entries.Single(entry => entry.Id == ids[1]);
        Assert.Equal(CapabilityNextAction.Repair, damaged.NextAction);
        Assert.True(damaged.Failed);
        Assert.True(rows.Single(row => row.Id == ids[1]).Failed);
        Assert.False(rows.Single(row => row.Id == ids[0]).Failed);
    }
}
