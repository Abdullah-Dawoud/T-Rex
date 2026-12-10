using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The tester's Save Copy makes a real copy and then says nothing: no toast he caught, and no line in the log to look at afterwards. This drives the
/// Save Copy button the app itself builds, with the file picker stubbed because the test window has none, and holds it to both halves of the promise:
/// the confirmation carries the path the person chose, and the log records the save - and records a failure differently.
/// </summary>
public sealed class SaveCopyConfirmationTests
{
    [AvaloniaFact]
    public async Task Save_Copy_names_where_the_file_went_and_leaves_a_line_either_way()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-save-copy-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        var outFolder = Path.Combine(root, "saved");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(outFolder);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace);
        try
        {
            main.Width = 1100;
            main.Height = 700;
            main.Show();
            main.Navigate("home");
            Pump(main);
            workspace.ShowSession(new Session { Id = "save-" + Guid.NewGuid().ToString("N"), Project = project });
            Pump(main);

            var source = Path.Combine(project, "r52a.txt");
            File.WriteAllText(source, "the file the tester saved");
            var destination = Path.Combine(outFolder, "r52a.txt");

            var panel = new WorkspacePanel(main);
            panel.AskSavePath = (name, extension) =>
            {
                Assert.Equal("r52a", name);
                Assert.Equal("txt", extension);
                return Task.FromResult<string?>(destination);
            };
            var actions = panel.ArtifactActions(source);
            var saveCopy = actions.GetLogicalDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Save Copy");
            saveCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var pass = 0; pass < 12; pass++) { Pump(main); await Task.Delay(30); }

            Assert.True(File.Exists(destination), "no copy was written");
            Assert.Equal(File.ReadAllText(source), File.ReadAllText(destination));

            var log = File.Exists(core.Log.CurrentFile) ? File.ReadAllText(core.Log.CurrentFile) : "";
            Assert.Contains("save_copy", log);
            // The line has to say where it went, or it cannot answer "where did my file go" after the toast is gone. The log is one JSON
            // object per line, so a Windows path is written with its backslashes escaped: the value is read out of the line rather than
            // searched for in the file, which only matched where the separator happens not to be escaped.
            string? LoggedDestination(string evt)
            {
                foreach (var line in File.ReadLines(core.Log.CurrentFile))
                {
                    if (!line.StartsWith('{')) continue;
                    using var entry = System.Text.Json.JsonDocument.Parse(line);
                    var root = entry.RootElement;
                    if (!root.TryGetProperty("event", out var name) || name.GetString() != evt) continue;
                    if (root.TryGetProperty("data", out var data) && data.TryGetProperty("destination", out var value)) return value.GetString();
                }
                return null;
            }
            Assert.Equal(destination, LoggedDestination("save_copy"));

            // The confirmation the person sees names the file and the folder it went into, which is what answers "where did my file go". It
            // cannot be held to the whole path: the toast shortens a message over 110 characters (MainWindow.ToastText) and a machine's temp
            // folder is what decides the length - /tmp leaves this destination at 67 characters, the Windows temp folder at 102, and the macOS
            // per-user temp folder past the limit. Measured with a destination 112 characters long, the whole path no longer fitted and the
            // toast read ".../saved/r52a.t…", losing the file name. What the toast can keep on every machine is the file inside its folder.
            var fileName = Path.GetFileName(destination);
            var folder = Path.GetFileName(Path.GetDirectoryName(destination)!);
            var named = folder + Path.DirectorySeparatorChar + fileName;
            var shown = main.GetVisualDescendants().OfType<TextBlock>()
                .Select(text => text.Text ?? "")
                .FirstOrDefault(text => text.Contains(named, StringComparison.Ordinal));
            Assert.True(shown is not null, $"no toast on screen names {named}: " + string.Join(" | ",
                main.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? "").Where(text => text.Length > 0).Take(20)));

            // A save that fails must not read like a save that worked.
            panel.AskSavePath = (_, _) => Task.FromResult<string?>(Path.Combine(root, "missing-folder", "r52a.txt"));
            saveCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var pass = 0; pass < 12; pass++) { Pump(main); await Task.Delay(30); }
            var afterFailure = File.ReadAllText(core.Log.CurrentFile);
            Assert.Contains("save_copy_failed", afterFailure);
            Assert.Contains("missing-folder", afterFailure);
        }
        finally
        {
            main.Close();
            workspace.Shutdown();
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static void Pump(MainWindow main)
    {
        for (var pass = 0; pass < 3; pass++) { main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }
}
