using System.Reflection;
using Avalonia.Headless.XUnit;
using Xunit;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

/// <summary>Saving the current project's settings keeps the open preview and recent-file tabs; leaving the project clears them.</summary>
public sealed class ProjectSettingsPreviewTests
{
    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    [AvaloniaFact]
    public void Changing_a_project_setting_leaves_the_preview_in_place()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-settings-preview-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var note = Path.Combine(project, "note.txt");
        File.WriteAllText(note, "Placeholder note");
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.Settings.Notifications.Enabled = false;
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace) { Width = 1280, Height = 820 };
        main.Show();
        try
        {
            var panel = Field<WorkspacePanel>(main, "_panel");
            var recent = Field<List<string>>(panel, "_recentPreviewFiles");
            panel.Open(note);
            Assert.Contains(note, recent);

            var profile = workspace.Project!;
            profile.UseGeneralWork = !profile.UseGeneralWork;
            workspace.SaveProject(profile);
            Assert.Contains(note, recent);

            workspace.ClearProject();
            Assert.Empty(recent);
        }
        finally { main.Close(); }
    }
}
