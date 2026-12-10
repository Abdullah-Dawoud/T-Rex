using Trex.Core;
using Trex.Core.Agents;
using Trex.Core.Connections;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexFileWorkspaceTests
{
    [AvaloniaFact]
    public async Task Running_request_keeps_last_valid_preview_and_opens_the_completed_artifact()
    {
        var root = Path.Combine(Path.GetTempPath(), "tirex-live-preview-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var note = Path.Combine(project, "note.txt");
        var cancellation = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(note, "Text with a typo", cancellation);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        core.Settings.Approvals.AskBeforeWrites = false;
        core.Settings.Approvals.SnapshotBeforeWrites = false;
        core.Settings.Notifications.Enabled = false;
        core.Settings.WorkspacePanelOpen = false;
        var adapter = new OutputAdapter(core.Platform);
        core.Settings.EnabledAgents = [adapter.Id];
        var adapters = (List<IAgentAdapter>)core.Registry.Adapters;
        adapters.Clear();
        adapters.Add(adapter);
        var workspace = new Workspace(core, project);
        var main = new MainWindow(workspace) { Width = 1280, Height = 820 };
        main.Navigate("home");
        main.Show();
        try
        {
            Assert.True(core.Settings.AutoPreviewCompletedArtifacts);
            Assert.True(await workspace.StartAsync("Fix the typo in note.txt", agentIds: [adapter.Id], mode: ChatMode.Build));
            await Until(() => adapter.Executing.Task.IsCompleted);
            await File.WriteAllTextAsync(note, "Validated draft", cancellation);
            await Until(() => workspace.Session?.Artifacts.Any(artifact => artifact.Path == note && artifact.Intermediate) == true);
            main.ShowSurface(WorkspaceSurface.Activity);
            await Until(() => main.GetVisualDescendants().OfType<Button>().Any(button =>
                AutomationProperties.GetName(button) == "Preview live output · note.txt"));
            var ready = main.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetName(button) == "Preview live output · note.txt");
            ready.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => PreviewText("Validated draft"));

            await File.WriteAllBytesAsync(note, [0, 1, 2, 3, 4], cancellation);
            await Until(() => TimelineTexts().Any(item => item.Contains("Update pending")));
            Assert.True(PreviewText("Validated draft"));
            Assert.True(workspace.IsRunning);

            main.SetPanelOpen(false);
            await File.WriteAllTextAsync(note, "Validated final output", cancellation);
            adapter.Finish.TrySetResult();
            await Until(() => !workspace.IsRunning && workspace.Settings.WorkspacePanelOpen && PreviewText("Validated final output"));
            // The timeline lives in the Timeline flyout of the compact toolbar; its content is read straight from the panel.
            var timeline = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(main.WorkspacePanel.TimelineFor(note)!).OfType<Expander>().Single(item =>
                Equals(item.Header, "Artifact timeline · 2"));
            Assert.Contains(main.WorkspacePanel.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Timeline: note.txt");
            var checkpoint = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(timeline).OfType<Button>()
                .Single(button => (button.Content as TextBlock ?? button.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault())?.Text?.StartsWith("Checkpoint ·") == true
                    || AutomationProperties.GetName(button)?.StartsWith("Checkpoint ·") == true);
            checkpoint.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => PreviewText("Validated draft"));
            // The older saved version is open. It must never carry the Final badge: that let a person copy or send it believing it was the finished file.
            string[] BadgeWords() => main.WorkspacePanel.GetVisualDescendants().OfType<TextBlock>().Select(item => item.Text ?? "").ToArray();
            Assert.Equal("Older copy", main.WorkspacePanel.OpenFileMode().Word);
            Assert.Contains(BadgeWords(), text => text.StartsWith("Older copy · ", StringComparison.Ordinal));
            Assert.Contains(BadgeWords(), text => text.StartsWith("You are looking at an older copy, saved", StringComparison.Ordinal));
            Assert.DoesNotContain("Final", BadgeWords());
            // Every hand-over control resolves its source through this one function: with the old version drawn it is the old bytes, not the live file.
            Assert.Equal("Validated draft", File.ReadAllText(main.WorkspacePanel.SourceShownFor(note)));
            Assert.True(main.WorkspacePanel.OlderCopyOpenFor(note));
            // Going back to the newest version says Final again, so the word follows the version that is open.
            var newest = Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(timeline).OfType<Button>()
                .Single(button => (button.Content as TextBlock ?? button.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault())?.Text == "Latest checkpoint");
            newest.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => PreviewText("Validated final output"));
            Assert.Equal("Final", main.WorkspacePanel.OpenFileMode().Word);
            Assert.Equal(File.ReadAllText(note), File.ReadAllText(main.WorkspacePanel.SourceShownFor(note)));
            Assert.False(main.WorkspacePanel.OlderCopyOpenFor(note));
        }
        finally
        {
            adapter.Finish.TrySetResult();
            workspace.Cancel();
            main.Close();
            workspace.Shutdown();
        }

        IEnumerable<string> TimelineTexts() => main.WorkspacePanel.TimelineFor(note) is { } timeline
            ? Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(timeline).OfType<TextBlock>().Select(item => item.Text ?? "") : [];
        bool PreviewText(string value) => main.WorkspacePanel.GetVisualDescendants().OfType<SelectableTextBlock>().Any(text => text.Text == value);
        async Task Until(Func<bool> condition)
        {
            for (var attempt = 0; attempt < 250 && !condition(); attempt++)
            {
                Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                await Task.Delay(24, cancellation);
            }
            Assert.True(condition(), "The expected artifact preview state was not reached.");
        }
    }

    [Fact]
    public void Primary_artifact_prefers_an_explicit_filename_and_keeps_ambiguous_outputs_selectable()
    {
        ArtifactPreviewObservation[] outputs = [new("my-report.pdf", null, null, "", false), new("image.png", null, null, "", false)];
        Assert.Equal("my-report.pdf", WorkspacePanel.PrimaryArtifact("Create my-report.pdf.", outputs));
        Assert.Null(WorkspacePanel.PrimaryArtifact("Create the requested deliverables.", outputs));
        Assert.Null(WorkspacePanel.PrimaryArtifact("Create summary-my-report.pdf", outputs));
        ArtifactPreviewObservation[] scene = [new("pavilion.blend", null, null, "", false), new("generate_pavilion.py", null, null, "", false)];
        Assert.Equal("pavilion.blend", WorkspacePanel.PrimaryArtifact("Make a small editable pavilion.", scene));
        Assert.Equal("generate_pavilion.py", WorkspacePanel.PrimaryArtifact("Show generate_pavilion.py.", scene));
        Assert.Null(WorkspacePanel.PrimaryArtifact("Make a small editable pavilion.", [.. scene, new("render.png", null, null, "", false)]));
    }

    [AvaloniaFact]
    public async Task Missing_native_project_shows_actionable_error_instead_of_preview_actions()
    {
        var root = Path.Combine(Path.GetTempPath(), "tirex-missing-preview-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        var panel = main.WorkspacePanel;
        if (panel.Parent is Border parent) parent.Child = null;
        var host = new Window { Content = panel, Width = 600, Height = 800 }; host.Show();
        try
        {
            panel.Open(Path.Combine(root, "missing.blend")); await panel.PreviewCompletion; host.UpdateLayout();
            Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), block => block.Text?.Contains("no longer at its saved location") == true);
            Assert.DoesNotContain(panel.GetVisualDescendants().OfType<Button>(), button => Avalonia.Automation.AutomationProperties.GetName(button) == "Create interactive preview");
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Actual_image_decodes_and_viewer_zoom_fit_and_comparison_work()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-image-review-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var imagePath = Path.Combine(root, "design.png");
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName,"Trex.slnx"))) repository = repository.Parent;
        File.Copy(Path.Combine(repository!.FullName,"src","Trex.Desktop","Assets","trex-256.png"), imagePath);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home"))); core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace); var panel = main.WorkspacePanel;
        if (panel.Parent is Border parent) parent.Child = null;
        var host = new Window { Content = panel, Width = 900, Height = 800 }; host.Show();
        try
        {
            panel.Open(imagePath); await panel.PreviewCompletion; host.UpdateLayout();
            Assert.True(panel.GetVisualDescendants().OfType<ImagePreview>().Any(), string.Join(" | ", panel.GetVisualDescendants().OfType<TextBlock>().Select(item => item.Text)));
            var viewer = Assert.Single(panel.GetVisualDescendants().OfType<ImagePreview>());
            Assert.Equal("256 × 256 pixels", viewer.Dimensions);
            viewer.SetZoom(2); Assert.Equal(2, viewer.Zoom);
            viewer.SetZoom(999); Assert.Equal(8, viewer.Zoom);
            viewer.Fit(); Assert.InRange(viewer.Zoom, .001, 1);
            Capture(host, "image-fit.png");
            await panel.ShowImageComparisonAsync(imagePath, imagePath); host.UpdateLayout();
            Assert.Equal(2, panel.GetVisualDescendants().OfType<ImagePreview>().Count());
            Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), block => block.Text?.StartsWith("Compare:") == true);
            Capture(host, "image-comparison.png");
        }
        finally { panel.Open(Path.Combine(root,"missing.txt")); await panel.PreviewCompletion; host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Pdf_and_office_subsets_show_inside_panel_and_replacing_large_preview_stays_responsive()
    {
        DocumentWebView.UseNativeView = false; // no browser engine in headless tests: the text fallback is what is under test here
        var root = Path.Combine(Path.GetTempPath(), "trex-doc-review-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var pdf = Path.Combine(root, "review.pdf"); await File.WriteAllTextAsync(pdf, "%PDF-1.4\n1 0 obj << /Length 30 >>\nstream\nBT (Verified PDF content) Tj ET\nendstream\nendobj\n%%EOF");
        var large = Path.Combine(root,"large.log"); await File.WriteAllTextAsync(large,new string('z',2_000_000));
        var office = Path.Combine(root,"review.pptx");
        using (var zip = System.IO.Compression.ZipFile.Open(office,System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("ppt/slides/slide1.xml").Open())) writer.Write("<slide><p><t>Slide evidence inside Trex</t></p></slide>");
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home"))); core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace); var panel = main.WorkspacePanel;
        if (panel.Parent is Border parent) parent.Child = null;
        var host = new Window { Content = panel, Width = 600, Height = 800 }; host.Show();
        try
        {
            panel.Open(large); panel.Open(pdf); await panel.PreviewCompletion; host.UpdateLayout();
            Assert.Contains(panel.GetVisualDescendants().OfType<SelectableTextBlock>(), block => block.Text?.Contains("Verified PDF content") == true);
            Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), block => block.Text?.Contains("No layout, OCR") == true);
            Assert.Contains(panel.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Native: review.pdf");
            Capture(host, "pdf-subset.png");
            panel.Open(office); await panel.PreviewCompletion; host.UpdateLayout();
            Assert.Contains(panel.GetVisualDescendants().OfType<SelectableTextBlock>(), block => block.Text?.Contains("Slide evidence inside Trex") == true);
            Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), block => block.Text?.Contains("no formatting") == true);
            Capture(host, "pptx-subset.png");
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Docx_and_interactive_stl_open_in_the_same_preview_surface()
    {
        DocumentWebView.UseNativeView = false; // no browser engine in headless tests: the text fallback is what is under test here
        // The same for the 3D viewer, and for a harder reason: a headless test thread on Windows is not an STA thread, so creating the
        // WebView2 control there throws a COM error (0x80010106) outside the viewer's own fallback, and the built-in viewer is the half
        // of this test that a runner can actually show.
        WebMeshPreview.UseNativeView = false;
        var root = Path.Combine(Path.GetTempPath(), "tirex-docx-stl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var document = Path.Combine(root, "review.docx");
        using (var zip = System.IO.Compression.ZipFile.Open(document, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("[Content_Types].xml").Open()))
                writer.Write("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>""");
            using (var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
                writer.Write("""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Verified DOCX content</w:t></w:r></w:p></w:body></w:document>""");
        }
        var mesh = Path.Combine(root, "triangle.stl");
        await File.WriteAllTextAsync(mesh, """
            solid triangle
              facet normal 0 0 1
                outer loop
                  vertex 0 0 0
                  vertex 1 0 0
                  vertex 0 1 0
                endloop
              endfacet
            endsolid triangle
            """, TestContext.Current.CancellationToken);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, root);
        var main = new MainWindow(workspace) { Width = 1280, Height = 820 };
        main.Show();
        try
        {
            var panel = main.WorkspacePanel;
            panel.Open(document);
            await panel.PreviewCompletion;
            main.UpdateLayout();
            Assert.Contains(panel.GetVisualDescendants().OfType<SelectableTextBlock>(), item => item.Text?.Contains("Verified DOCX content") == true);
            panel.Open(mesh);
            await panel.PreviewCompletion;
            main.UpdateLayout();
            Assert.Single(panel.GetVisualDescendants().OfType<MeshPreview>()).ResetView();
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    [AvaloniaFact]
    public async Task Opt_in_installed_blender_converts_a_real_scene_inside_the_side_panel()
    {
        if (Environment.GetEnvironmentVariable("TREX_BLENDER_PATH") is not { Length: > 0 }) return;
        var root = Path.Combine(Path.GetTempPath(), "tirex-blender-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var scene = Path.Combine(root, "scene.blend");
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        core.Settings.FirstRunComplete = true;
        core.Settings.CheckForUpdates = false;
        var blender = core.ProductionTools.Inspect(ProductionTools.FindDefinition("blender")!).Executable;
        Assert.NotNull(blender);
        var cancellation = TestContext.Current.CancellationToken;
        var fixture = await core.Runner.RunAsync(new()
        {
            FileName = blender, WorkingDirectory = root, Timeout = TimeSpan.FromSeconds(45), Label = "Create preview test scene",
            Arguments = ["--background", "--factory-startup", "--disable-autoexec", "--python-exit-code", "1",
                "--python-expr", "import bpy; bpy.ops.wm.save_as_mainfile(filepath='scene.blend', compress=False)"],
        }, cancellation);
        Assert.True(fixture.Succeeded);
        Assert.True(File.Exists(scene));
        var cache = new ArtifactPreviewCache(Path.Combine(root, "versions"));
        var file = new FileInfo(scene);
        Assert.True((await cache.CaptureAsync(root, new(scene, file.LastWriteTimeUtc, file.Length, "", true), cancellation)).Current);

        var workspace = new Workspace(core, root);
        var main = new MainWindow(workspace) { Width = 1280, Height = 820 };
        main.Show();
        try
        {
            var panel = main.WorkspacePanel;
            panel.Open(scene);
            await panel.PreviewCompletion;
            main.UpdateLayout();
            panel.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Create interactive preview")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(main.Dialogs.IsOpen);
            main.Dialogs.Close(0);
            for (var attempt = 0; attempt < 250 && !panel.GetVisualDescendants().OfType<MeshPreview>().Any(); attempt++)
            {
                Dispatcher.UIThread.RunJobs();
                main.UpdateLayout();
                await Task.Delay(40, cancellation);
            }
            Assert.Single(panel.GetVisualDescendants().OfType<MeshPreview>()).ResetView();
            Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), item => item.Text == "scene.blend");
        }
        finally { main.Close(); workspace.Shutdown(); }
    }

    private static void Capture(Window host, string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        var output = Path.Combine(root!.FullName, ".tmp", "trex-intelligence-visual-review");
        Directory.CreateDirectory(output);
        using var frame = host.CaptureRenderedFrame(); Assert.NotNull(frame);
        frame.Save(Path.Combine(output, name), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    /// <summary>
    /// A chat that was saved and reopened, with the file opened in Preview the way the result card and the Files list open it, and then the newest
    /// version chosen from the timeline itself. The word over the file comes from the bytes: the delivery record's time and count cannot decide it,
    /// because a record written at a different moment than the snapshot made a byte-identical file read "Checkpoint" while the first open of the
    /// same file read "Final". <paramref name="staleRecord"/> rewrites that record after the run; <paramref name="changeTheFile"/> writes
    /// different bytes to the file after the newest version was saved.
    /// </summary>
    private static async Task<(string Word, string[] Words, string Timeline, string Note, WorkspacePanel Panel, Action Close)> Reopen(
        bool staleRecord, bool changeTheFile)
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-reopened-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        var note = Path.Combine(project, "note.txt");
        var home = Path.Combine(root, "home");
        var cancellation = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(note, "Text with a typo", cancellation);
        string sessionId;
        {
            var core = new TrexCore(PlatformFactory.Create(home));
            core.Settings.FirstRunComplete = true;
            core.Settings.CheckForUpdates = false;
            core.Settings.Approvals.AskBeforeWrites = false;
            core.Settings.Approvals.SnapshotBeforeWrites = false;
            core.Settings.Notifications.Enabled = false;
            core.Settings.WorkspacePanelOpen = false;
            var adapter = new OutputAdapter(core.Platform);
            core.Settings.EnabledAgents = [adapter.Id];
            var adapters = (List<IAgentAdapter>)core.Registry.Adapters;
            adapters.Clear();
            adapters.Add(adapter);
            var workspace = new Workspace(core, project);
            var main = new MainWindow(workspace) { Width = 1280, Height = 820 };
            try
            {
                main.Navigate("home");
                main.Show();
                Assert.True(await workspace.StartAsync("Fix the typo in note.txt", agentIds: [adapter.Id], mode: ChatMode.Build));
                await UntilRun(() => adapter.Executing.Task.IsCompleted);
                await File.WriteAllTextAsync(note, "Validated draft", cancellation);
                await UntilRun(() => workspace.Session?.Artifacts.Any(artifact => artifact.Path == note && artifact.Intermediate) == true);
                await File.WriteAllTextAsync(note, "Validated final output", cancellation);
                adapter.Finish.TrySetResult();
                await UntilRun(() => !workspace.IsRunning);
                var session = workspace.Session ?? throw new InvalidOperationException("The run left no session.");
                sessionId = session.Id;
                if (staleRecord && session.Artifacts.FirstOrDefault(artifact => artifact.Path == note) is { } record)
                {
                    record.ModifiedUtc = (record.ModifiedUtc ?? DateTime.UtcNow).AddHours(-2);
                    record.Bytes += 7;
                }
                Assert.True(core.Sessions.Save(session));
            }
            finally
            {
                adapter.Finish.TrySetResult();
                main.Close();
                workspace.Shutdown();
            }

            async Task UntilRun(Func<bool> condition)
            {
                for (var attempt = 0; attempt < 250 && !condition(); attempt++)
                {
                    Dispatcher.UIThread.RunJobs();
                    main.UpdateLayout();
                    await Task.Delay(24, cancellation);
                }
                Assert.True(condition(), "The expected run state was not reached.");
            }
        }

        if (changeTheFile) await File.WriteAllTextAsync(note, "Something else entirely", cancellation);
        var reopened = new TrexCore(PlatformFactory.Create(home));
        reopened.Settings.FirstRunComplete = true;
        reopened.Settings.CheckForUpdates = false;
        reopened.Settings.Notifications.Enabled = false;
        var again = new Workspace(reopened, project);
        var window = new MainWindow(again) { Width = 1280, Height = 820 };
        window.Navigate("home");
        window.Show();
        try
        {
            var saved = reopened.Sessions.Load(sessionId) ?? throw new InvalidOperationException("The saved chat did not load.");
            again.ShowSession(saved);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            // The result card's preview button and the Files list both open a file this way.
            window.WorkspacePanel.Open(note);
            await UntilPreview(() => window.WorkspacePanel.TimelineFor(note) is not null);
            // No timeline row is clicked: the open path itself has to decide the word, because a person who never opens the flyout still reads it.
            await UntilPreview(() => window.WorkspacePanel.OpenFileMode().Word.Length > 0 && window.WorkspacePanel.TimelineFor(note) is not null);
            var words = window.WorkspacePanel.GetVisualDescendants().OfType<TextBlock>().Select(item => item.Text ?? "").ToArray();
            var timelineText = string.Join(" | ", Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window.WorkspacePanel.TimelineFor(note)!).OfType<TextBlock>().Select(item => item.Text ?? ""));
            return (window.WorkspacePanel.OpenFileMode().Word, words, timelineText, note, window.WorkspacePanel,
                () => { window.Close(); again.Shutdown(); });
        }
        catch
        {
            window.Close();
            again.Shutdown();
            throw;
        }

        async Task UntilPreview(Func<bool> condition)
        {
            for (var attempt = 0; attempt < 250 && !condition(); attempt++)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                await Task.Delay(24, cancellation);
            }
            Assert.True(condition(), "The expected preview state was not reached.");
        }
    }

    /// <summary>
    /// The tester's sequence: open the file, change it behind the app's back, close the tab, open it again, then put the bytes back and open it once
    /// more. The word has to follow the file on every open; it used to be the first paint's answer for the rest of the session.
    /// </summary>
    [AvaloniaFact]
    public async Task A_file_that_changes_and_is_put_back_between_opens_reads_Checkpoint_then_Final()
    {
        var reopened = await Reopen(staleRecord: false, changeTheFile: false);
        var cancellation = TestContext.Current.CancellationToken;
        try
        {
            Assert.Equal("Final", reopened.Word);
            var original = await File.ReadAllTextAsync(reopened.Note, cancellation);
            await File.WriteAllTextAsync(reopened.Note, original + "\nanother line\n", cancellation);
            reopened.Panel.Open(reopened.Note);
            await UntilWord("Checkpoint");
            Assert.DoesNotContain("Final", PanelWords());

            await File.WriteAllTextAsync(reopened.Note, original, cancellation);
            reopened.Panel.Open(reopened.Note);
            await UntilWord("Final");
            Assert.DoesNotContain(PanelWords(), text => text.Contains("Final snapshot unavailable", StringComparison.Ordinal));
        }
        finally { reopened.Close(); }

        async Task UntilWord(string expected)
        {
            for (var attempt = 0; attempt < 250 && reopened.Panel.OpenFileMode().Word != expected; attempt++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(24, cancellation);
            }
            Assert.Equal(expected, reopened.Panel.OpenFileMode().Word);
        }
        string[] PanelWords() => reopened.Panel.GetVisualDescendants().OfType<TextBlock>().Select(item => item.Text ?? "").ToArray();
    }

    [AvaloniaFact]
    public async Task A_reopened_chat_whose_record_is_stale_but_whose_bytes_match_reads_Final()
    {
        var reopened = await Reopen(staleRecord: true, changeTheFile: false);
        try
        {
            Assert.Equal("Final", reopened.Word);
            Assert.DoesNotContain("Final snapshot unavailable", reopened.Timeline);
            // The row names the place it goes; the verdict is the chip's word, and both are on screen at once without contradicting.
            Assert.Contains("Latest checkpoint", reopened.Timeline);
            Assert.Equal(File.ReadAllText(reopened.Note), File.ReadAllText(reopened.Panel.SourceShownFor(reopened.Note)));
        }
        finally { reopened.Close(); }
    }

    [AvaloniaFact]
    public async Task A_reopened_chat_whose_file_changed_after_the_newest_version_reads_Checkpoint_and_never_Final()
    {
        var reopened = await Reopen(staleRecord: false, changeTheFile: true);
        try
        {
            Assert.Equal("Checkpoint", reopened.Word);
            Assert.DoesNotContain("Final", reopened.Words);
        }
        finally { reopened.Close(); }
    }

    private sealed class OutputAdapter(IPlatformService platform) : CliAgentAdapter(new ProcessRunner(platform), platform)
    {
        public TaskCompletionSource Executing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override string Id => "preview-fixture";
        public override string Name => "Local output writer";
        public override string Provider => "Local";
        public override string Description => "Writes a declared file through the request test.";
        public override IReadOnlySet<Capability> Capabilities { get; } = new HashSet<Capability> { Capability.ReadFiles, Capability.WriteFiles, Capability.Planning };
        protected override string[] CommandNames => [];
        public override AgentSetupInfo Setup { get; } = new() { OfficialUrl = "https://example.invalid" };
        public override PrivacyKind PrivacyFor(string? model) => PrivacyKind.Local;
        public override string DataDestination(string? model) => "Local";
        public override AgentDetection Detect(IPlatformService platform) => new() { Id = Id, Name = Name, Status = AgentStatus.Supported, Path = "preview-fixture", Version = "1.0.0" };
        public override Task<AgentDetection> CheckHealthAsync(AgentDetection detection, CancellationToken cancellationToken) => Task.FromResult(detection);

        public override async Task<AgentRunResult> RunAsync(AgentDetection detection, AgentInvocation invocation, CancellationToken cancellationToken)
        {
            if (!invocation.AllowWrites)
                return new() { Outcome = RunOutcome.Ok, Text = """{"goal_status":"COMPLETE","reason":"File saved.","verification":"Validated final output saved.","tasks":[]}""" };
            Executing.TrySetResult();
            await Finish.Task.WaitAsync(cancellationToken);
            return new() { Outcome = RunOutcome.Ok, Text = """{"result":"Saved note.txt and confirmed its contents."}""" };
        }
    }
}
