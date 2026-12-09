using Trex.Core.Attachments;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Platform.Storage;

namespace Trex.Desktop.Pages;

public sealed partial class WorkspacePanel
{
    private CancellationTokenSource? _previewCancellation;
    private readonly List<ImagePreview> _previewImages = [];
    private readonly List<string> _recentPreviewFiles = [];
    private InlineVideoPlayer? _previewVideo;
    private WebMeshPreview? _previewMesh;
    private ContentControl? _previewTimelineSlot;
    private int _fileCount;
    public Task PreviewCompletion { get; private set; } = Task.CompletedTask;
    private string? _previewReadPath;
    private bool _previewIsGeometryConversion;

    private static (long Bytes, DateTime Modified)? PreviewStamp(string? path)
    {
        if (path is null) return null;
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? (file.Length, file.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>
    /// The file a live HTML preview renders: the file itself while it exists, wherever it is (the user can preview any local file they
    /// choose, inside the open project or not), otherwise the saved copy at <paramref name="readPath"/>. There is no project-membership
    /// rule here; the earlier expression only read like one (operator precedence reduced it to File.Exists(path)).
    /// </summary>
    private ContentControl? _previewModeSlot;

    internal static string LivePageSource(string path, string readPath) => File.Exists(path) ? path : readPath;

    /// <summary>What the badge means, in words a person who is not a build system would use.</summary>
    public static string ModeTip(string mode) => mode switch
    {
        "LIVE" => "This file is still being written. It finishes when the run does.",
        "Checkpoint" => "An earlier copy of this file, saved partway through the run. The finished file comes later.",
        "Older copy" => "An earlier saved version of this file. A later version exists, so this is not the finished file.",
        "Preview copy" => "A copy of your file, made only so it can be shown here. Your file is unchanged.",
        _ => "The finished file this chat made.",
    };

    /// <summary>
    /// The one word for the open file's state, and whether it is still being written. The panel header reads this, so the header and the badge over
    /// the file cannot say different things about the same file (the header read "Preview LIVE" over a file whose own badge said "Final").
    /// </summary>
    internal (string Word, bool Live) OpenFileMode()
    {
        var capture = _selectedFile is { } path ? _artifactCaptures.GetValueOrDefault(path) : null;
        var live = _workspace.IsRunning && capture is { Current: true };
        return (ModeWordFor(capture, live), live);
    }

    /// <summary>
    /// The word over the open file. A saved version opened from the timeline is not the last one written, so it is never "Final": Preview follows the
    /// version the person opened, and the badge says what that version is. Calling an older copy Final let it be copied or sent as the finished file.
    /// </summary>
    private string ModeWordFor(ArtifactPreviewCapture? capture, bool live)
    {
        if (live) return "LIVE";
        if (_previewIsGeometryConversion) return "Preview copy";
        if (capture is not null && _previewReadPath is { } opened)
        {
            var shown = capture.Versions.ToList().FindIndex(version => string.Equals(version.File, opened, StringComparison.Ordinal));
            if (shown > 0) return "Older copy";
        }
        // Final only when the timeline agrees: a capture that is not current says "Final snapshot unavailable", so the chip must not claim Final beside it.
        return capture is { Artifact.Intermediate: true } or { Current: false } ? "Checkpoint" : "Final";
    }

    /// <summary>
    /// The file a hand-over control (Save, Save Copy, Save as) must read for <paramref name="path"/>: the version drawn on screen, not the live file.
    /// Two buttons on one screen used to hand over different bytes, one the old checkpoint and one the current file. Resolved at click time.
    /// </summary>
    internal string SourceShownFor(string path) =>
        !_previewIsGeometryConversion && _selectedFile is { } open && SessionStore.SamePath(open, path) && _previewReadPath is { } read && File.Exists(read) ? read : path;

    /// <summary>True while an older saved version of <paramref name="path"/> is the one drawn. Controls that can only act on the live file are refused then.</summary>
    /// <summary>Restates the word over the open file from the version list and the file's own bytes.</summary>
    internal void RefreshModeWord(string path)
    {
        if (_previewModeSlot is not null) _previewModeSlot.Content = ModeBadge(path);
    }

    internal bool OlderCopyOpenFor(string path) =>
        _selectedFile is { } open && SessionStore.SamePath(open, path) && ModeWordFor(_artifactCaptures.GetValueOrDefault(path), false) == "Older copy";

    /// <summary>When the open older version was saved, or null when the newest (or an unversioned file) is open.</summary>
    private DateTimeOffset? OlderCopySavedAt(string path)
    {
        if (_artifactCaptures.GetValueOrDefault(path) is not { } capture || _previewReadPath is not { } opened) return null;
        var shown = capture.Versions.ToList().FindIndex(version => string.Equals(version.File, opened, StringComparison.Ordinal));
        return shown > 0 ? capture.Versions[shown].Modified : null;
    }

    /// <summary>
    /// Refuses a control that can only act on the live file while an older copy is drawn, and says which version is on screen and how to get back
    /// in one sentence. Greying the control would have taught nothing; the refusal names the version and the way out.
    /// </summary>
    private bool RefuseWhileOlderCopyOpen(string path, string action)
    {
        if (!OlderCopyOpenFor(path)) return false;
        var savedAt = OlderCopySavedAt(path);
        var version = savedAt is { } at ? $"An older copy, saved {at.ToLocalTime():HH:mm}, is open." : "An older copy is open.";
        _window.Toast("An older copy is open", $"{version} Open Timeline and choose the latest to {action}.", ToastKind.Info);
        return true;
    }

    private void ShowPreview(string? path, string? readPath = null, bool geometryConversion = false)
    {
        _selectedFile = path;
        _previewReadPath = readPath;
        _previewIsGeometryConversion = geometryConversion;
        _previewTimelineSlot = null;
        _previewCancellation?.Cancel(); _previewCancellation?.Dispose();
        _previewCancellation = path is null ? null : new();
        _previewVideo?.Dispose(); _previewVideo = null;
        _previewMesh?.Dispose(); _previewMesh = null;
        foreach (var image in _previewImages) image.Dispose();
        _previewImages.Clear();
        if (path is null)
        {
            PreviewCompletion = Task.CompletedTask;
            _preview.Content = Kit.EmptyState(Icons.Search, "Preview", "Choose an attached file or output in Files. Images, PDF text, Office text, Markdown and code open locally.",
                Kit.Button("Choose local file", () => _ = ChoosePreviewAsync(), "", Icons.Folder));
            return;
        }
        if (!_recentPreviewFiles.Contains(path, StringComparer.OrdinalIgnoreCase)) _recentPreviewFiles.Add(path);
        if (_recentPreviewFiles.Count > 12) _recentPreviewFiles.RemoveAt(0);
        _preview.Content = new Border { Padding = new Thickness(16), Child = Kit.Column(8, PreviewHeader(path), Kit.Text("Loading bounded local preview…", "caption"), Kit.Button("Cancel preview", () => _previewCancellation?.Cancel(), "subtle")) };
        PreviewCompletion = LoadPreviewAsync(path, readPath ?? path, geometryConversion, _previewCancellation!.Token);
    }

    /// <summary>
    /// Two slim bars and nothing else above the content. Row 1: the file tabs and the mode (LIVE, Final, Checkpoint). Row 2: one compact toolbar
    /// (run, edit, timeline, native app, folder, save a copy, copy path, more). Timeline and details open as flyouts, so they never take height.
    /// </summary>
    /// <summary>The word and tick over the open file, built from the version list and the file itself every time it is asked for.</summary>
    private Control ModeBadge(string path)
    {
        var capture = _artifactCaptures.GetValueOrDefault(path);
        var live = _workspace.IsRunning && capture is { Current: true };
        var modeWord = ModeWordFor(capture, live);
        // A tick means confirmed and finished, so only the finished file carries one. LIVE has no glyph.
        var olderAt = modeWord == "Older copy" ? OlderCopySavedAt(path) : null;
        var badge = Kit.Badge(olderAt is { } saved ? $"Older copy · {saved.ToLocalTime():HH:mm}" : modeWord, live ? Tone.Success : Tone.Neutral, modeWord == "Final" ? Icons.Check : "");
        badge.VerticalAlignment = VerticalAlignment.Center;
        // The badge is one word of jargon; the tip says in plain words what the file in front of the person actually is.
        ToolTip.SetTip(badge, ModeTip(modeWord));
        return badge;
    }

    private Control PreviewHeader(string path)
    {
        var tabItems = _recentPreviewFiles.Select(file => (Control?)Kit.Row(0,
            Kit.Button(Path.GetFileName(file), () => Open(file), SessionStore.SamePath(file, path) ? "primary" : "subtle"),
            Kit.IconButton(Icons.Close, "Close " + Path.GetFileName(file), () =>
            {
                _recentPreviewFiles.Remove(file);
                ShowPreview(SessionStore.SamePath(file, path) ? _recentPreviewFiles.LastOrDefault() : path);
            }))).ToArray();
        var tabs = new ScrollViewer
        {
            Content = Kit.Row(2, tabItems), VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        // The mode sits in its own slot so a version list that arrives after the first paint can restate it, instead of the first paint's word standing
        // for the rest of the session.
        _previewModeSlot = new ContentControl { Content = ModeBadge(path) };
        var mode = _previewModeSlot;
        var tabRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        tabRow.Children.Add(tabs);
        Grid.SetColumn(mode, 1);
        tabRow.Children.Add(mode);

        Button Compact(string label, string icon, string tip, Action action, bool iconOnly = false)
        {
            var button = iconOnly ? Kit.IconButton(icon, label + ": " + Path.GetFileName(path), action) : Kit.Button(label, action, "subtle", icon, tip);
            if (iconOnly) { button.MinHeight = 26; button.MinWidth = 26; button.Padding = new Thickness(4); }
            if (!iconOnly) { button.Padding = new Thickness(6, 1); button.MinHeight = 24; button.FontSize = 12; }
            ToolTip.SetTip(button, tip);
            Avalonia.Automation.AutomationProperties.SetName(button, label + ": " + Path.GetFileName(path));
            return button;
        }

        var editor = _workspace.PreferredEditor;
        var edit = Compact("Edit", Icons.Keyboard, editor is null ? "No supported editor detected" : "Edit the source in " + editor.Name + ". This does not run or preview the file.", () =>
        {
            if (!_workspace.OpenInEditor(path)) _window.Toast("No code editor found", "Install VS Code or another supported editor, then rescan agents.", ToastKind.Info);
        }, iconOnly: true);
        _previewTimelineSlot = new ContentControl { Content = PreviewTimeline(path) };
        var timeline = Compact("Timeline", Icons.History, "Versions of this output", () => { }, iconOnly: true);
        timeline.IsVisible = _previewTimelineSlot.Content is not null;
        timeline.Flyout = new Flyout { Content = new Border { MaxWidth = 420, Child = _previewTimelineSlot }, Placement = PlacementMode.BottomEdgeAlignedLeft };
        _previewTimelineSlot.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty) timeline.IsVisible = _previewTimelineSlot.Content is not null;
        };

        var choices = new List<(string, string)> { ("", "First detected") };
        choices.AddRange(_workspace.Editors().Select(item => (item.Id, item.Name)));
        var editorPicker = Kit.SettingRow("Code editor", "Used by Edit.", Kit.Combo(choices, _workspace.Settings.PreferredEditor, value =>
        {
            _workspace.Settings.PreferredEditor = value;
            _workspace.SaveSettings();
            ShowPreview(path, _previewReadPath, _previewIsGeometryConversion);
        }, 180));
        var details = Kit.Column(6,
            Kit.Selectable(Trex.Core.Runtime.Redactor.ForReading(path), "caption").Trimmed(320),
            PreviewMetadata(_previewReadPath ?? path, path),
            RelatedOutputs(path),
            editorPicker,
            Kit.Wrap(
                Kit.Button("Attach to task", () =>
                {
                    if (RefuseWhileOlderCopyOpen(path, "attach this file")) return;
                    if (_workspace.IsRunning) { _window.Toast("A request is running", "Attach files before starting the next task.", ToastKind.Info); return; }
                    if (!_workspace.PendingAttachments.Contains(path) && _workspace.PendingAttachments.Count < AttachmentService.MaxFiles && AttachmentService.Classify(path) != AttachmentKind.Unsupported)
                        _workspace.PendingAttachments.Add(path);
                    BuildFiles();
                }, "subtle"),
                AttachmentService.Classify(path) == AttachmentKind.Image ? Kit.Button("Compare image", () => _ = CompareImageAsync(_previewReadPath ?? path), "subtle") : null));
        var more = Compact("More", Icons.Info, "Details, attach to task and editor choice", () => { }, iconOnly: true);
        more.Flyout = new Flyout { Content = new Border { MaxWidth = 460, Child = details }, Placement = PlacementMode.BottomEdgeAlignedRight };

        var snapshot = _previewIsGeometryConversion ? null : _previewReadPath;
        var toolbar = Kit.Row(2, ArtifactRunButton(path), edit, timeline,
            Compact("Native", Icons.External, "Open in the app that owns this file type", () => _ = OpenExternallyAsync(path), iconOnly: true),
            Compact("Folder", Icons.Folder, "Show in the file manager", () => Reveal(path), iconOnly: true),
            Compact("Save", Icons.Download, "Save a copy", () => _ = SaveOutputAsync(SourceShownFor(path), Path.GetFileName(path)), iconOnly: true),
            Compact("Path", Icons.Copy, "Copy the file path", () => { if (!RefuseWhileOlderCopyOpen(path, "copy this file")) _ = _window.CopyAsync(path); }, iconOnly: true),
            more);
        var toolbarScroll = new ScrollViewer
        {
            Content = toolbar, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        // A persistent line, not a popover: which version is on screen and the way back, so nobody reads an old file as the latest.
        var shown = _artifactCaptures.GetValueOrDefault(path);
        var olderAt = ModeWordFor(shown, _workspace.IsRunning && shown is { Current: true }) == "Older copy" ? OlderCopySavedAt(path) : null;
        var olderLine = olderAt is { } at
            ? Kit.Text($"You are looking at an older copy, saved {at.ToLocalTime():g}. A newer version exists. Open Timeline and choose the latest to go back.", "caption", "WarningBrush")
            : null;
        if (olderLine is not null) olderLine.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        return Kit.Column(1, tabRow, olderLine, toolbarScroll);
    }

    internal Control ArtifactActions(string path, bool includePreview = true, string? snapshot = null)
    {
        var preview = includePreview ? Kit.Button("Open Preview", () => Open(path), "subtle", Icons.File) : null;
        if (preview is not null)
            Avalonia.Automation.AutomationProperties.SetName(preview, "Open Preview for " + Path.GetFileName(path));
        return Kit.Wrap(preview, Kit.Button("Open Native App", () => _ = OpenExternallyAsync(path), "subtle", Icons.External),
            Kit.Button("Open Folder", () => Reveal(path), "subtle", Icons.Folder),
            Kit.Button("Save Copy", () => _ = SaveOutputAsync(snapshot ?? SourceShownFor(path), Path.GetFileName(path)), "subtle"),
            Kit.Button("Copy Path", () => { if (!RefuseWhileOlderCopyOpen(path, "copy this file")) _ = _window.CopyAsync(path); }, "subtle", Icons.Copy));
    }

    private Control PreviewMetadata(string path, string logicalPath)
    {
        var session = _workspace.Thread.Append(_workspace.Session).OfType<Session>()
            .LastOrDefault(turn => turn.Artifacts.Any(item => SessionStore.SamePath(item.Path, logicalPath)));
        var artifact = session?.Artifacts.LastOrDefault(item => SessionStore.SamePath(item.Path, logicalPath));
        var source = session?.Tasks.FirstOrDefault(task => task.Id == artifact?.TaskId)?.Label ?? artifact?.TaskId;
        var file = new FileInfo(path);
        var format = file.Extension.TrimStart('.').ToUpperInvariant();
        var checkpoint = _artifactCaptures.GetValueOrDefault(logicalPath)?.Versions.FirstOrDefault(item => item.File == path);
        var metadata = file.Exists ? $"{format} · {file.Length:N0} bytes · {checkpoint?.Modified.ToLocalTime() ?? file.LastWriteTime:g}" : format;
        return Kit.Text(string.Join(" · ", new[] { metadata, source, artifact?.ProducingAgent,
            artifact?.Intermediate == true ? "Intermediate" : "", artifact?.Sha256.Length == 64 ? "SHA-256 recorded" : "",
            artifact?.Revisions.Count > 0 ? $"{artifact.Revisions.Count + 1} recorded revisions" : "" }
            .Where(value => !string.IsNullOrWhiteSpace(value))), "caption");
    }

    public async Task ChoosePreviewAsync()
    {
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Preview local file", AllowMultiple = false });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) Open(path);
    }

    /// <summary>
    /// True while <paramref name="token"/> belongs to the load the user asked for last. Showing a preview cancels the previous load
    /// without waiting for it, so an older load that finishes late must not replace the newer file.
    /// </summary>
    internal static bool IsCurrentLoad(CancellationTokenSource? current, CancellationToken token) =>
        current is not null && current.Token == token && !token.IsCancellationRequested;

    private void ShowLoaded(Control content, CancellationToken token)
    {
        if (IsCurrentLoad(_previewCancellation, token)) _preview.Content = content;
    }

    private async Task LoadPreviewAsync(string path, string readPath, bool geometryConversion, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(readPath)) throw new FileNotFoundException("This file is no longer at its saved location. Choose another file or restore it before retrying.");
            var extension = Path.GetExtension(readPath).ToLowerInvariant();
            var format = ArtifactFormats.For(geometryConversion ? readPath : path);
            if (format.Viewer == ArtifactViewer.NativeProject)
            {
                var native = Kit.Column(10, PreviewHeader(path), Kit.Text(format.Label, "subtitle"),
                    Kit.Text(ArtifactRunner.Plan(path) is { } runPlan
                        ? $"{runPlan.Action} shows the result here. {runPlan.Description}"
                        : "T-Rex has no preview for this format. Open it in its own app, or export a model from it in STL, OBJ, glTF or FBX and open that here.", "small"));
                // Only a Blender project still needs this: T-Rex cannot read a .blend file itself, and a conversion is the one route to a
                // picture of it. Every other 3D format now opens in the viewer directly.
                if (format.NativeTool == "blender")
                    native.Children.Add(Kit.Button("Convert a copy with Blender to preview it", () =>
                    {
                        var current = _artifactCaptures.GetValueOrDefault(path)?.Versions.FirstOrDefault();
                        var input = current is not null && current.File == readPath && PreviewStamp(path) == (current.Bytes, current.Modified) ? path : readPath;
                        _ = ConvertBlenderPreviewAsync(path, input, token);
                    }, "primary", Icons.Graph));
                ShowLoaded(new ScrollViewer { Content = new Border { Padding = new Thickness(16), Child = native } }, token);
                return;
            }
            if (format.Viewer == ArtifactViewer.Mesh)
            {
                if (WebMeshPreview.CanShow(readPath, out var meshExtension))
                {
                    var light = Application.Current?.ActualThemeVariant == ThemeVariant.Light;
                    var web = await WebMeshPreview.CreateAsync(_workspace.Core.Platform.Paths.CacheRoot, readPath, light, token);
                    token.ThrowIfCancellationRequested();
                    _previewMesh = web;
                    var caption = Kit.Text("Reading the model…", "caption");
                    var webHeader = Kit.Column(8, PreviewHeader(path), caption,
                        geometryConversion ? Kit.Text("Converted geometry · Materials and animation are omitted.", "caption") : null,
                        Kit.Button("Reset view", web.ResetView, "subtle"));
                    DockPanel.SetDock(webHeader, Dock.Top);
                    ShowLoaded(new DockPanel { Margin = new Thickness(4), Children = { webHeader, web } }, token);
                    var report = await web.Completion;
                    token.ThrowIfCancellationRequested();
                    if (report.Ready)
                    {
                        caption.Text = $"Shaded · {report.Triangles:N0} triangles"
                            + (report.Textures > 0 ? " · textured" : "")
                            + (report.Animated ? " · animated" : "")
                            + " · Drag to orbit, middle-drag to pan, wheel to zoom, double-click to reset";
                        return;
                    }
                    // The full viewer could not run on this machine: the built-in one still draws STL, OBJ and glTF. Any other failure is
                    // the file's own, so the sentence stands alone and nothing pretends to have shown it.
                    if (report.Code is "no-engine" or "no-webgl" && meshExtension is ".stl" or ".obj" or ".glb" or ".gltf")
                    {
                        await ShowBuiltInMeshAsync(path, readPath, token);
                        return;
                    }
                    ShowLoaded(new ScrollViewer { Content = new Border { Padding = new Thickness(16), Child = Kit.Column(10, PreviewHeader(path), Kit.Text(report.Sentence, "small")) } }, token);
                    return;
                }
                await ShowBuiltInMeshAsync(path, readPath, token);
                return;
            }
            // A web page the agent wrote is shown rendered, live: the embedded browser reloads it as the agent saves new versions.
            // See LivePageSource for which file is rendered.
            if (extension is ".html" or ".htm")
            {
                try
                {
                    var source = LivePageSource(path, readPath);
                    var livePage = new WebPreview(_window);
                    livePage.Show(new Uri(Path.GetFullPath(source)), Path.GetDirectoryName(Path.GetFullPath(source)));
                    var pageHeader = Kit.Column(6, PreviewHeader(path));
                    DockPanel.SetDock(pageHeader, Dock.Top);
                    ShowLoaded(new DockPanel { Margin = new Thickness(4), Children = { pageHeader, livePage } }, token);
                    return;
                }
                catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or PlatformNotSupportedException or UriFormatException or IOException)
                { _workspace.Core.Log.Write("html_preview_unavailable", new { error = ex.GetType().Name }); }
            }
            // PDF and Word files show as real pages, not as extracted text. If the embedded browser is unavailable the text preview below is the fallback.
            if (DocumentWebView.CanRender(readPath))
            {
                try
                {
                    var pages = DocumentWebView.Create(readPath, _workspace.Core.Platform.Paths.CacheRoot);
                    var documentHeader = Kit.Column(8, PreviewHeader(path));
                    DockPanel.SetDock(documentHeader, Dock.Top);
                    ShowLoaded(new DockPanel { Margin = new Thickness(4), Children = { documentHeader, pages } }, token);
                    return;
                }
                catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or PlatformNotSupportedException or InvalidDataException or IOException or System.Xml.XmlException)
                { _workspace.Core.Log.Write("document_view_unavailable", new { extension, error = ex.GetType().Name }); }
            }
            var result = await FilePreviewService.LoadAsync(readPath, token);
            token.ThrowIfCancellationRequested();
            Control body;
            var svg = format.Viewer == ArtifactViewer.Vector;
            var video = format.Viewer == ArtifactViewer.Media || result.Kind == AttachmentKind.Video ? _workspace.Thread.Append(_workspace.Session).OfType<Session>()
                .SelectMany(turn => turn.Artifacts).LastOrDefault(item => SessionStore.SamePath(item.Path, path)) : null;
            var poster = video is { PreviewSha256.Length: 64 } ? video.PreviewPath : null;
            if (format.Viewer == ArtifactViewer.Media)
                body = _previewVideo = new InlineVideoPlayer(_window, readPath,
                    _artifactCaptures.GetValueOrDefault(path)?.Versions.FirstOrDefault(item => item.File == readPath)?.Digest ?? video?.Sha256 ?? "");
            else if (result.Kind == AttachmentKind.Video && !string.IsNullOrWhiteSpace(poster) && File.Exists(poster))
            {
                body = new GraphArtifactThumbnail(new AgentGraphNode(path, AgentGraphNodeKind.Artifact, Path.GetFileName(path),
                    "", "", "", "", "", "", [], ThumbnailPath: poster, ThumbnailSha256: video!.PreviewSha256)) { Height = 260 };
            }
            else if (result.Supported && (result.Kind == AttachmentKind.Image || svg))
            {
                if (svg)
                {
                    try
                    {
                        var vector = await ImagePreview.LoadSvgAsync(readPath, token);
                        vector.Height = 340;
                        if (token.IsCancellationRequested) { vector.Dispose(); return; }
                        _previewImages.Add(vector);
                        body = Kit.Column(10, vector,
                            new Expander { Header = "View SVG source", Content = new ScrollViewer { MaxHeight = 260, Content = Kit.Selectable(result.Text, "mono") } },
                            Kit.Button("Export PNG", () => _ = ExportSvgAsync(readPath, Path.GetFileNameWithoutExtension(path)), "subtle"));
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
                        or InvalidOperationException or NotSupportedException or FormatException or System.Xml.XmlException or PlatformNotSupportedException)
                    {
                        // The source was read and validated to get here: a renderer refusal shows that source, not a dead end.
                        _workspace.Core.Log.Write("svg_preview_unavailable", new { error = ex.GetType().Name });
                        var fallback = SvgSourceFallback(result.Text, ex.Message);
                        var source = Kit.Selectable(fallback.Source, "mono"); source.TextWrapping = TextWrapping.Wrap;
                        body = Kit.Column(8, Kit.Text(fallback.Note, "caption"), new ScrollViewer { Content = source, MaxHeight = 420 });
                    }
                }
                else
                {
                    var image = await ImagePreview.LoadAsync(readPath, token);
                    if (token.IsCancellationRequested) { image.Dispose(); return; }
                    _previewImages.Add(image); body = image;
                }
            }
            else
            {
                var text = Kit.Selectable(result.Text, "mono"); text.TextWrapping = TextWrapping.Wrap;
                body = new ScrollViewer { Content = extension == ".md" && result.Supported
                    ? Markdown.View(result.Text, copy: value => _ = _window.CopyAsync(value)) : text,
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
            }
            // Chrome stays minimal: the note is only shown when it carries a limitation, and copying the text is one icon.
            var noteText = _previewVideo is not null || !string.IsNullOrWhiteSpace(poster) ? "" : result.Limitation;
            var note = Kit.Text(noteText, "caption"); note.TextWrapping = TextWrapping.Wrap; note.IsVisible = noteText.Length > 0;
            var header = Kit.Column(2, PreviewHeader(path), note,
                result.Supported && result.Kind != AttachmentKind.Image && result.Text.Length > 0 ? Kit.IconButton(Icons.Copy, "Copy preview text", () => _ = _window.CopyAsync(result.Text)) : null);
            var page = new DockPanel { Margin = new Thickness(4) };
            DockPanel.SetDock(header, Dock.Top); page.Children.Add(header); page.Children.Add(body);
            ShowLoaded(page, token);
        }
        catch (OperationCanceledException) { if (_previewCancellation?.Token == token) _preview.Content = Kit.Text("Preview cancelled.", "caption"); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or NotSupportedException or System.Text.Json.JsonException or FormatException or KeyNotFoundException or IndexOutOfRangeException)
        {
            if (!token.IsCancellationRequested) _preview.Content = Kit.Column(8, PreviewHeader(path), Kit.Selectable("Preview unavailable: " + ex.Message, "small"));
        }
    }

    /// <summary>
    /// What the preview shows when the vector renderer refuses a file whose text was already read: that source, with the
    /// failure named above it. The source is never replaced by a one-line error.
    /// </summary>
    internal static (string Note, string Source) SvgSourceFallback(string source, string problem) =>
        ($"The vector preview could not be rendered ({Trex.Core.Runtime.Redactor.Redact(problem)}). Showing the source that was read instead.", source);

    /// <summary>
    /// The built-in renderer: a software drawing of the triangles, used only when this machine has no web view the full viewer can run in.
    /// It reads STL, OBJ and glTF, and its limits are its own; the sentence it shows says what it could not read, never a framework message.
    /// </summary>
    private async Task ShowBuiltInMeshAsync(string path, string readPath, CancellationToken token)
    {
        try
        {
            var extension = Path.GetExtension(readPath).ToLowerInvariant();
            var mesh = await Task.Run(() => extension switch
            {
                ".stl" => StlMesh.Read(readPath, token),
                ".obj" => StlMesh.ReadObj(readPath, token),
                _ => StlMesh.ReadGltf(readPath, token),
            }, token);
            token.ThrowIfCancellationRequested();
            var viewer = new MeshPreview(mesh);
            var meshHeader = Kit.Column(8, PreviewHeader(path), Kit.Text(
                $"Built-in viewer · {mesh.Preview.Count:N0} of {mesh.TriangleCount:N0} triangles · Drag to rotate, middle-drag to pan, wheel to zoom", "caption"),
                Kit.Button("Reset view", viewer.ResetView, "subtle"));
            DockPanel.SetDock(meshHeader, Dock.Top);
            ShowLoaded(new DockPanel { Margin = new Thickness(4), Children = { meshHeader, viewer } }, token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            var extension = Path.GetExtension(readPath).ToLowerInvariant();
            ShowLoaded(new ScrollViewer { Content = new Border { Padding = new Thickness(16), Child = Kit.Column(10, PreviewHeader(path), Kit.Text(WebMeshPreview.SentenceFor("unreadable", extension), "small")) } }, token);
        }
    }

    private async Task ExportSvgAsync(string path, string name)
    {
        try
        {
            var destination = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export vector as PNG", SuggestedFileName = name + ".png", DefaultExtension = "png" });
            if (destination is null) return;
            var bytes = await Task.Run(() =>
            {
                Trex.Core.Memory.MemorySelectedFiles.DemandRegular(path);
                if (new FileInfo(path).Length > PreviewLimits.MaxSvgCharacters * 4L) throw new InvalidDataException("SVG exceeds its export size limit.");
                return StaticSvgRenderer.Render(File.ReadAllText(path), CancellationToken.None);
            });
            await using var stream = await destination.OpenWriteAsync(); stream.SetLength(0); await stream.WriteAsync(bytes);
            _window.Toast("PNG exported", destination.Name, ToastKind.Success);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        { _window.Toast("PNG export failed", error.Message, ToastKind.Error); }
    }

    private async Task CompareImageAsync(string original)
    {
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose image to compare", AllowMultiple = false });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } other) return;
        if (AttachmentService.Classify(other) != AttachmentKind.Image) { _window.Toast("Unsupported image", "Choose PNG, JPEG, WebP, GIF or BMP.", ToastKind.Info); return; }
        await ShowImageComparisonAsync(original, other);
    }

    public async Task ShowImageComparisonAsync(string original, string other)
    {
        _manualPreview = true;
        _pinnedVersion = true;
        var logicalPath = _selectedFile ?? original;
        _previewCancellation?.Cancel(); _previewCancellation?.Dispose(); _previewCancellation = new();
        _previewVideo?.Dispose(); _previewVideo = null;
        foreach (var image in _previewImages) image.Dispose();
        _previewImages.Clear();
        // Reuse one cancellation generation; loading either image can be cancelled by opening another file.
        var token = _previewCancellation!.Token;
        ImagePreview? left = null, right = null;
        var committed = false;
        try
        {
            left = await ImagePreview.LoadAsync(original, token);
            token.ThrowIfCancellationRequested();
            right = await ImagePreview.LoadAsync(other, token);
            token.ThrowIfCancellationRequested();
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 12 };
            grid.Children.Add(left); Grid.SetColumn(right, 1); grid.Children.Add(right);
            var originalName = Path.GetFileName(logicalPath);
            var otherName = _artifactCaptures.TryGetValue(logicalPath, out var capture) && capture.Versions.Any(version => version.File == other)
                ? "saved checkpoint" : Path.GetFileName(other);
            var header = Kit.Column(6, PreviewHeader(logicalPath), Kit.Text($"Compare: {originalName} / {otherName}. Pan and zoom each image independently.", "caption"));
            var page = new DockPanel { Margin = new Thickness(4) }; DockPanel.SetDock(header, Dock.Top); page.Children.Add(header); page.Children.Add(grid);
            _preview.Content = page;
            _previewImages.Add(left); _previewImages.Add(right);
            committed = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        { if (!token.IsCancellationRequested) _window.Toast("Cannot compare image", ex.Message, ToastKind.Error); }
        finally { if (!committed) { left?.Dispose(); right?.Dispose(); } }
    }
}
