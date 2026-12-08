using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// An imported settings file restores permission and grant settings. Nothing is applied until the changes are named and confirmed, and the terminal
/// refuses to apply one on its own.
/// </summary>
public sealed class SettingsImportPreviewTests
{
    [Fact]
    public void A_preview_names_the_settings_it_would_change_and_writes_nothing()
    {
        using var sandbox = new Sandbox("settings-import-preview");
        var core = sandbox.Core();
        core.Settings.Theme = ThemeChoice.Dark;
        core.Settings.Permissions.ExternalCommunication = true;
        core.SaveSettings(core.Settings);
        var file = Path.Combine(sandbox.Root, "export.json");
        core.SettingsStore.ExportTo(file, includeProjects: true, ["context7"]);

        core.Settings.Theme = ThemeChoice.Light;
        core.Settings.Permissions.ExternalCommunication = false;
        core.SaveSettings(core.Settings);

        var preview = core.SettingsStore.PreviewImport(file, includeProjects: true);

        Assert.Contains(preview.Changes, change => change.Contains("permission", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(preview.Changes, change => change.Contains("theme", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(["context7"], preview.Skills);
        // A preview writes nothing: the stored settings are still the current ones.
        Assert.Equal(ThemeChoice.Light, core.SettingsStore.Load().Theme);
        Assert.False(core.SettingsStore.Load().Permissions.ExternalCommunication);
    }

    [Fact]
    public void Applying_a_preview_restores_the_exported_settings_and_grants()
    {
        using var sandbox = new Sandbox("settings-import-apply");
        var core = sandbox.Core();
        core.Settings.Theme = ThemeChoice.Dark;
        core.Settings.Permissions.ExternalCommunication = true;
        core.SaveSettings(core.Settings);
        var file = Path.Combine(sandbox.Root, "export.json");
        core.SettingsStore.ExportTo(file, includeProjects: true, ["context7"]);

        core.Settings.Theme = ThemeChoice.Light;
        core.Settings.Permissions.ExternalCommunication = false;
        core.SaveSettings(core.Settings);

        var skills = core.SettingsStore.ApplyImport(core.SettingsStore.PreviewImport(file, includeProjects: true));

        Assert.Equal(["context7"], skills);
        Assert.Equal(ThemeChoice.Dark, core.SettingsStore.Load().Theme);
        Assert.True(core.SettingsStore.Load().Permissions.ExternalCommunication);
    }

    [Fact]
    public void An_import_that_would_change_nothing_reports_no_changes()
    {
        using var sandbox = new Sandbox("settings-import-noop");
        var core = sandbox.Core();
        var file = Path.Combine(sandbox.Root, "export.json");
        core.SettingsStore.ExportTo(file, includeProjects: true, []);

        Assert.Empty(core.SettingsStore.PreviewImport(file, includeProjects: true).Changes);
    }
}
