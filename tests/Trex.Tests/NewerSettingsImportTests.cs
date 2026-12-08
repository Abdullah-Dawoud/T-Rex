using System.Text.Json.Nodes;
using Trex.Core.Settings;

namespace Trex.Tests;

// Work order item 113: Import had none of Load's newer-schema guard, so a newer export lost fields and was rewritten as current.
public sealed class NewerSettingsImportTests
{
    [Fact]
    public void An_export_from_a_newer_version_is_refused_and_the_settings_are_untouched()
    {
        using var sandbox = new Sandbox("newer-import");
        var core = sandbox.Core();
        core.Settings.Theme = ThemeChoice.Light;
        core.SaveSettings(core.Settings);
        var before = File.ReadAllText(sandbox.Platform.Paths.Settings);
        var file = Path.Combine(sandbox.Root, "export.json");
        core.SettingsStore.ExportTo(file, includeProjects: false);
        var export = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        export["settings"]!["schema_version"] = TrexSettings.CurrentSchema + 1;
        export["settings"]!["theme"] = "dark";
        export["settings"]!["setting_from_the_future"] = "kept only by a newer T-Rex";
        File.WriteAllText(file, export.ToJsonString());

        var refused = Assert.Throws<InvalidDataException>(() => core.SettingsStore.PreviewImport(file, includeProjects: false));

        Assert.Contains("newer T-Rex", refused.Message);
        Assert.Equal(before, File.ReadAllText(sandbox.Platform.Paths.Settings));
        Assert.Equal(ThemeChoice.Light, core.SettingsStore.Load().Theme);
    }
}
