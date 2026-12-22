using Trex.Core.Attachments;
using Trex.Core.Sessions;
using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

public sealed partial class WorkspacePanel
{
    private readonly ContentControl _artifactNotice = new() { IsVisible = false, Margin = new Thickness(8, 4) };
    private readonly Dictionary<string, ArtifactPreviewCapture> _artifactCaptures =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly ArtifactPreviewCache _artifactPreviewCache;
    private ArtifactPreviewObservation[] _completedOutputs = [];
    private CancellationTokenSource _artifactScope = new();
    private Session? _artifactSession;
    private Session? _completedArtifactSession;
    private bool _captureRunning;
    private bool _captureAgain;
    private bool _pinnedVersion;
    private bool _manualPreview;
    private bool _artifactClosed;

    private bool CanReadArtifacts => !_workspace.Core.SafeMode && _workspace.Settings.Permissions.ReadFiles;

    private void ResetArtifactPreviews()
    {
        _artifactScope.Cancel();
        _artifactScope.Dispose();
        _artifactScope = new();
        _artifactSession = null;
        _completedArtifactSession = null;
        _artifactCaptures.Clear();
        _completedOutputs = [];
        _captureAgain = false;
        _pinnedVersion = false;
        _manualPreview = false;
        SetArtifactNotice(null);
    }

    private void OnRequestFinished(Session session)
    {
        if (!ReferenceEquals(session, _workspace.Session)) return;
        _completedArtifactSession = session;
        QueueArtifactCapture();
    }

    private void QueueArtifactCapture()
    {
        if (_artifactClosed || !CanReadArtifacts || _workspace.Session is not { } session
            || session.Project.Length == 0 || !(_workspace.IsRunning || ReferenceEquals(session, _completedArtifactSession))) return;
        if (!ReferenceEquals(session, _artifactSession))
        {
            var final = _completedArtifactSession;
            _artifactScope.Cancel();
            _artifactScope.Dispose();
            _artifactScope = new();
            _artifactSession = session;
            _completedArtifactSession = ReferenceEquals(final, session) ? session : null;
            _artifactCaptures.Clear();
            _autoOpenedLive.Clear();
            _completedOutputs = [];
            SetArtifactNotice(null);
        }
        _captureAgain = true;
        if (!_captureRunning) _ = CaptureArtifactsAsync();
    }

    private async Task CaptureArtifactsAsync()
    {
        _captureRunning = true;
        try
        {
            while (_captureAgain && _artifactSession is { } session && CanReadArtifacts)
            {
                _captureAgain = false;
                var token = _artifactScope.Token;
                var observations = PreviewObservations(session);
                try
                {
                    await CaptureEach(observations, async artifact =>
                    {
                        if (!CanReadArtifacts || !ReferenceEquals(session, _workspace.Session)) return false;
                        if (_artifactCaptures.TryGetValue(artifact.Path, out var existing) && existing.Artifact == artifact) return true;
                        var capture = await _artifactPreviewCache.CaptureAsync(session.Project, artifact, token);
                        if (token.IsCancellationRequested || !CanReadArtifacts || !ReferenceEquals(session, _workspace.Session)) return false;
                        _artifactCaptures[artifact.Path] = capture;
                        PresentLiveCapture(capture);
                        return true;
                    }, ArtifactCaptureFailed, token);
                    if (!token.IsCancellationRequested && CanReadArtifacts && ReferenceEquals(session, _workspace.Session)
                        && ReferenceEquals(session, _completedArtifactSession) && !_captureAgain)
                    {
                        _completedArtifactSession = null;
                        if (_workspace.Settings.AutoPreviewCompletedArtifacts)
                            PresentCompletedArtifacts(session.Request, observations.Where(item => !item.Intermediate).ToArray());
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Showing the finished outputs failed; later requests still capture.
                    ArtifactCaptureFailed(ex);
                }
            }
        }
        finally { _captureRunning = false; }
    }

    /// <summary>
    /// Runs <paramref name="step"/> for each item until it returns false. A failure on one item,
    /// other than this capture being cancelled, is reported and the next item still runs, so a
    /// bad file does not stop the live preview for the rest of the session.
    /// </summary>
    internal static async Task CaptureEach<T>(IEnumerable<T> items, Func<T, Task<bool>> step, Action<Exception> failed, CancellationToken token)
    {
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!await step(item)) return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { failed(ex); }
        }
    }

    private void ArtifactCaptureFailed(Exception error) =>
        // Only the type: the message can carry file paths or contents from the project.
        _workspace.Core.Log.Write("artifact_capture_failed", new { error = error.GetType().Name });

    private static ArtifactPreviewObservation[] PreviewObservations(Session session)
    {
        lock (session)
            return ArtifactDelivery.Files(session)
                .Where(item => item.Operation != "deleted" && IsPreviewCandidate(item.Path) && !ArtifactDelivery.IsNoise(item.Path, session.Project))
                .OrderByDescending(item => MentionsFile(session.Request, item.Path))
                .Take(16)
                .Select(item => new ArtifactPreviewObservation(item.Path, item.ModifiedUtc, item.Bytes, item.Sha256, item.Intermediate)).ToArray();
    }

    private static bool IsPreviewCandidate(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return ArtifactFormats.For(path).Viewer != ArtifactViewer.External && !name.StartsWith('.')
            && !name.EndsWith("-poster", StringComparison.OrdinalIgnoreCase)
            && !name.EndsWith("-thumbnail", StringComparison.OrdinalIgnoreCase)
            && !Path.GetExtension(path).Equals(".log", StringComparison.OrdinalIgnoreCase);
    }

    private static bool MentionsFile(string request, string path)
    {
        var name = Path.GetFileName(path);
        if (name.Length == 0) return false;
        for (var offset = 0; offset < request.Length;)
        {
            var start = request.IndexOf(name, offset, StringComparison.OrdinalIgnoreCase);
            if (start < 0) break;
            var end = start + name.Length;
            if ((start == 0 || !NameCharacter(request[start - 1]))
                && (end == request.Length || !NameCharacter(request[end])
                    || request[end] == '.' && (end == request.Length - 1 || !NameCharacter(request[end + 1])))) return true;
            offset = end;
        }
        return false;

        static bool NameCharacter(char value) => char.IsLetterOrDigit(value) || value is '_' or '-' or '.';
    }

    internal static string? PrimaryArtifact(string request, IReadOnlyList<ArtifactPreviewObservation> artifacts)
    {
        if (artifacts.Count == 1) return artifacts[0].Path;
        var mentioned = artifacts.Where(item => MentionsFile(request, item.Path)).Take(2).ToArray();
        if (mentioned.Length != 0) return mentioned.Length == 1 ? mentioned[0].Path : null;
        var scenes = artifacts.Where(item => Path.GetExtension(item.Path).Equals(".blend", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        // The Python source is useful for reproducibility, while the scene is the previewable result.
        return scenes.Length == 1 && artifacts.All(item => item == scenes[0]
            || Path.GetExtension(item.Path).Equals(".py", StringComparison.OrdinalIgnoreCase)) ? scenes[0].Path : null;
    }

    private void PresentLiveCapture(ArtifactPreviewCapture capture)
    {
        var path = capture.Artifact.Path;
        if (_selectedFile is { } selected && SessionStore.SamePath(selected, path))
        {
            var latest = capture.Versions.FirstOrDefault();
            if (!_pinnedVersion && capture.Current && latest is not null && _previewReadPath != latest.File)
                ShowPreview(path, latest.File);
            else if (_previewTimelineSlot is not null)
                _previewTimelineSlot.Content = PreviewTimeline(path);
            return;
        }
        // Visual work (a page, image, video or 3D model) opens in the panel by itself the first time it appears, so the person watches it being made.
        // A preview the person chose, or one they closed, is never taken over again.
        if (_workspace.IsRunning && capture.Current && capture.Versions.Length > 0 && _workspace.Settings.AutoPreviewCompletedArtifacts
            && IsVisualArtifact(path) && (!_manualPreview || !SelectedIsVisual) && (!_pinnedVersion || !SelectedIsVisual) && _autoOpenedLive.Add(path))
        {
            ShowPreview(path, capture.Versions.FirstOrDefault()?.File);
            _previewUsed = true;
            _window.ShowSurface(WorkspaceSurface.Preview);
            SetArtifactNotice(null);
            return;
        }
        if (_workspace.IsRunning && capture.Current && capture.Versions.Length > 0 && _artifactNotice.Content is null)
            SetArtifactNotice(Kit.Button("Preview live output · " + Path.GetFileName(path), () => Open(path), "subtle", Icons.Eye));
    }

    private readonly HashSet<string> _autoOpenedLive = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The preview shows media or a page. A note, plan or source file never counts as work the person is watching.</summary>
    private bool SelectedIsVisual => _selectedFile is { } file && IsVisualArtifact(file);

    /// <summary>
    /// The deliverable to show when a run ends, even a run that ended partly or failed late: the newest finished video or audio clip, then a 3D model,
    /// a page, a vector drawing or an image. Numbered frames and posters never win over a real output.
    /// </summary>
    internal static string? PrimaryDeliverable(IReadOnlyList<ArtifactPreviewObservation> artifacts)
    {
        static int Rank(string path)
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            var name = Path.GetFileNameWithoutExtension(path);
            if (extension is ".mp4" or ".mov" or ".webm" or ".mkv" or ".mp3" or ".wav" or ".ogg" or ".m4a") return 6;
            if (extension is ".glb" or ".gltf") return 5;
            if (extension is ".html" or ".htm") return 4;
            if (!IsVisualArtifact(path)) return 0;
            return System.Text.RegularExpressions.Regex.IsMatch(name, @"(^|[_\-. ])(frame|tmp|temp|scratch)?[_\-. ]?\d{3,}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? 1 : 3;
        }
        return artifacts.Where(item => Rank(item.Path) > 0).OrderByDescending(item => Rank(item.Path)).ThenByDescending(item => item.Modified)
            .Select(item => item.Path).FirstOrDefault();
    }

    /// <summary>A website or UI page, an image, a video or audio clip, a vector drawing or a 3D model: work worth watching live.</summary>
    internal static bool IsVisualArtifact(string path) =>
        ArtifactFormats.For(path).Viewer is ArtifactViewer.Image or ArtifactViewer.Vector or ArtifactViewer.Mesh or ArtifactViewer.Media
        || Path.GetExtension(path).ToLowerInvariant() is ".html" or ".htm";

    private void PresentCompletedArtifacts(string request, ArtifactPreviewObservation[] artifacts)
    {
        if (artifacts.Length == 0) return;
        _completedOutputs = artifacts;
        // The person is with Spino: the result waits in its own chat instead of taking over the panel here.
        if (SpinoSide) return;
        var primary = PrimaryArtifact(request, artifacts) ?? PrimaryDeliverable(artifacts);
        if (primary is not null && _artifactCaptures.TryGetValue(primary, out var captured) && captured.Current
            && (!_window.PanelOpen
                || !IsKeyboardFocusWithin && (_selected == WorkspaceSurface.Activity
                    || _selected == WorkspaceSurface.Preview && (!SelectedIsVisual || !_manualPreview && !_pinnedVersion))))
        {
            _pinnedVersion = false;
            _manualPreview = false;
            ShowPreview(primary, captured.Versions.FirstOrDefault()?.File);
            _previewUsed = true;
            _window.ShowSurface(WorkspaceSurface.Preview);
            SetArtifactNotice(null);
            return;
        }
        var list = artifacts.OrderByDescending(item => item.Path == primary).Select(item => (Control?)
            Kit.Button(Path.GetFileName(item.Path), () => Open(item.Path), "subtle", Icons.File)).ToArray();
        SetArtifactNotice(Kit.Column(4, Kit.Text(primary is null ? "Choose a completed output" : "Result ready", "caption"),
            new ScrollViewer { MaxHeight = 100, Content = Kit.Wrap(list) }));
    }

    private Control? RelatedOutputs(string path)
    {
        if (!_completedOutputs.Any(item => SessionStore.SamePath(item.Path, path))) return null;
        var others = _completedOutputs.Where(item => !SessionStore.SamePath(item.Path, path)).ToArray();
        return others.Length == 0 ? null : new Expander { Header = $"Other outputs · {others.Length}",
           Content = Kit.Wrap(others.Select(item => (Control?)Kit.Button(Path.GetFileName(item.Path), () => Open(item.Path), "subtle", Icons.File)).ToArray()) };
    }

    private async Task LoadSavedPreviewTimelineAsync(string path, CancellationToken token)
    {
        // Every open asks again: the word over the file is the file's bytes against the newest saved version, and a cached answer from an earlier
        // open is exactly what made the same file read Final after it changed and Checkpoint after it was put back.
        if (_workspace.IsRunning || !CanReadArtifacts) return;
        var session = _workspace.Thread.Append(_workspace.Session).OfType<Session>()
            .LastOrDefault(item => item.Project.Length > 0 && ArtifactDelivery.Files(item).Any(artifact => SessionStore.SamePath(artifact.Path, path)));
        if (session is null) return;
        var artifact = ArtifactDelivery.Files(session).First(item => SessionStore.SamePath(item.Path, path));
        try
        {
            var versions = await _artifactPreviewCache.HistoryAsync(session.Project, path, token);
            if (token.IsCancellationRequested || _workspace.IsRunning || !CanReadArtifacts || versions.Length == 0
                || _selectedFile is not { } selected || !SessionStore.SamePath(selected, path)) return;
            var observation = new ArtifactPreviewObservation(path, artifact.ModifiedUtc, artifact.Bytes, artifact.Sha256, artifact.Intermediate);
            // The word over the file follows the bytes, not the delivery record: identical content means the screen shows the file, so Final is honest
            // whatever the record says about when it was written. A file that cannot be read is not current, and then no surface says Final.
            var current = await ArtifactPreviewCache.SameContentAsync(path, versions[0], token);
            _artifactCaptures[path] = new(observation, versions, current);
            if (_previewTimelineSlot is not null) _previewTimelineSlot.Content = PreviewTimeline(path);
            // The chip and the timeline note are drawn from the same capture, so the answer that just arrived restates both.
            if (_selectedFile is { } stillShown && SessionStore.SamePath(stillShown, path)) RefreshModeWord(path);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void SetArtifactNotice(Control? notice)
    {
        _artifactNotice.Content = notice;
        _artifactNotice.IsVisible = notice is not null && _selected != WorkspaceSurface.Preview;
    }

    /// <summary>The timeline content the Timeline flyout shows for a file (also used by tests, since a closed flyout is not in the visual tree).</summary>
    internal Control? TimelineFor(string path) => PreviewTimeline(path);

    private Control? PreviewTimeline(string path)
    {
        if (!CanReadArtifacts || !_artifactCaptures.TryGetValue(path, out var captured)) return null;
        var versions = captured.Versions.Where(version => File.Exists(version.File)).ToArray();
        if (versions.Length == 0)
            return captured.Current ? null : Kit.Text(captured.Artifact.Intermediate
                ? "Waiting for a previewable checkpoint." : "A validated snapshot is unavailable for this output.", "caption");
        var choices = new List<Control?>();
        for (var index = 0; index < versions.Length; index++)
        {
            var checkpoint = versions[index];
            // The top row is a button that takes a person to the newest version, so it names the place it goes. The verdict ("Final") is the chip's job,
            // which says what is on screen; the row used to change its word with the capture's currency, so the same button read two ways.
            var label = index == 0 ? "Latest checkpoint" : $"Checkpoint · {checkpoint.Modified.ToLocalTime():g}";
            var isLatest = index == 0;
            var button = Kit.Button(label, () =>
            {
                _manualPreview = true;
                _pinnedVersion = !isLatest;
                ShowPreview(path, checkpoint.File);
            }, _previewReadPath == checkpoint.File ? "primary" : "subtle");
            // A tooltip clipped at the window edge hid the time it was naming, so it wraps inside a fixed width instead of running off.
            ToolTip.SetTip(button, new TextBlock { Text = $"{checkpoint.Modified.ToLocalTime():G} · {checkpoint.Bytes:N0} bytes", TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 320 });
            choices.Add(button);
        }
        if (versions.Length > 1 && ArtifactFormats.For(path).Viewer == ArtifactViewer.Image)
        {
            var pair = ComparePair(versions.Select(version => version.File).ToArray(), _previewReadPath);
            if (pair is { } files)
                choices.Add(Kit.Button("Compare checkpoints", () => _ = ShowImageComparisonAsync(files.Left, files.Right), "subtle"));
        }
        return Kit.Column(3, captured.Current ? null : Kit.Text(
                captured.Artifact.Intermediate ? "Update pending · Last validated checkpoint available"
                    : "Final snapshot unavailable · Last validated checkpoint available", "caption"),
            new Expander { Header = $"Artifact timeline · {versions.Length}", Content = Kit.Wrap(choices.ToArray()) });
    }

    /// <summary>
    /// The two checkpoints a comparison shows: the one being previewed against the next one, or the two most recent when
    /// nothing is previewed. Two distinct checkpoints, never a checkpoint against itself.
    /// </summary>
    internal static (string Left, string Right)? ComparePair(IReadOnlyList<string> versions, string? previewPath)
    {
        if (versions.Count < 2) return null;
        var left = previewPath is not null && versions.Contains(previewPath, StringComparer.Ordinal) ? previewPath : versions[0];
        var right = versions.FirstOrDefault(file => !string.Equals(file, left, StringComparison.Ordinal));
        return right is null ? null : (left, right);
    }
}
