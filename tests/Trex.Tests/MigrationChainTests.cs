using System.Text.Json.Nodes;
using Trex.Core.Settings;

namespace Trex.Tests;

// Work order item 114: the migration chain never checked that it reached CurrentSchema, so a missing step was skipped forever.
public sealed class MigrationChainTests
{
    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Every_old_schema_migrates_to_exactly_the_current_schema(int fromSchema)
    {
        using var sandbox = new Sandbox("migration-chain");
        var node = new JsonObject { ["schema_version"] = fromSchema };
        // Throws MigrationIncompleteException when CurrentSchema was raised without a step for it.
        Assert.NotNull(Migrations.Run(node, fromSchema, sandbox.Platform.Paths, null));
    }

    [Fact]
    public void A_missing_step_fails_loudly()
    {
        using var sandbox = new Sandbox("migration-gap");
        var node = new JsonObject { ["schema_version"] = 7 };
        var gap = Assert.Throws<MigrationIncompleteException>(() => Migrations.Run(node, 7, sandbox.Platform.Paths, null, TrexSettings.CurrentSchema + 1));
        Assert.Equal(TrexSettings.CurrentSchema, gap.Reached);
        Assert.Equal(TrexSettings.CurrentSchema + 1, gap.Target);
    }

    [Fact]
    public void An_old_settings_file_is_saved_at_the_current_schema()
    {
        using var sandbox = new Sandbox("migration-load");
        File.WriteAllText(sandbox.Platform.Paths.Settings, """{ "schema_version": 7 }""");
        new SettingsStore(sandbox.Platform.Paths).Load();
        var saved = JsonNode.Parse(File.ReadAllText(sandbox.Platform.Paths.Settings))!;
        Assert.Equal(TrexSettings.CurrentSchema, saved["schema_version"]!.GetValue<int>());
    }
}
