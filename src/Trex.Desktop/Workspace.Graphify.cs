using Trex.Core.Projects;
using Trex.Core.Runtime;
using Avalonia.Threading;

namespace Trex.Desktop;

public sealed partial class Workspace
{
    private FileSystemWatcher? _graphWatch;
    private CancellationTokenSource? _graphWatchLifetime;
    private DispatcherTimer? _graphDebounce;
    private string? _graphWatchKey;

    private void UpdateGraphWatch()
    {
        var project = Project;
        if (IsSideThread) return; // the chat this thread belongs to already watches the folder
        if (project is not { GraphifyEnabled: true, GraphifyAutoIndex: true } || Core.Skills.SafeMode
            || !Settings.Permissions.ReadFiles || Core.Graphify.Installed is null || !Directory.Exists(project.Path))
        {
            StopGraphWatch();
            return;
        }
        var key = project.Path + "\n" + string.Join("\n", project.IgnoredFolders);
        if (_graphWatchKey == key) return;
        StopGraphWatch();
        try
        {
            var lifetime = new CancellationTokenSource();
            _graphWatchLifetime = lifetime;
            var token = lifetime.Token;
            var watch = new FileSystemWatcher(project.Path) { IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
            _graphWatch = watch;
            _graphWatchKey = key;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _graphDebounce = timer;
            var scheduled = 0;
            var running = false;
            timer.Tick += async (_, _) =>
            {
                if (running) return;
                timer.Stop();
                if (token.IsCancellationRequested) return;
                running = true;
                try { await Core.Graphify.IndexAsync(project.Path, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                { Core.Log.Error("graphify_background_index_failed", ex); }
                finally { running = false; }
            };
            var ignored = ProjectScanner.DefaultIgnored.Concat(project.IgnoredFolders)
                .Append("graphify-out").Append("code-graphs").ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool Relevant(string path) => !Path.GetRelativePath(project.Path, path)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(ignored.Contains);
            void Queue()
            {
                if (token.IsCancellationRequested || Interlocked.Exchange(ref scheduled, 1) != 0) return;
                Dispatcher.UIThread.Post(() =>
                {
                    Interlocked.Exchange(ref scheduled, 0);
                    if (token.IsCancellationRequested) return;
                    timer.Stop();
                    timer.Start();
                }, DispatcherPriority.Background);
            }
            void Changed(object sender, FileSystemEventArgs e) { if (Relevant(e.FullPath)) Queue(); }
            watch.Changed += Changed;
            watch.Created += Changed;
            watch.Deleted += Changed;
            watch.Renamed += (_, e) => { if (Relevant(e.FullPath) || Relevant(e.OldFullPath)) Queue(); };
            watch.Error += (_, _) => Queue();
            watch.EnableRaisingEvents = true;
            Queue();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            StopGraphWatch();
            Core.Log.Error("graphify_watch_unavailable", ex);
        }
    }

    private void StopGraphWatch()
    {
        _graphWatchKey = null;
        _graphDebounce?.Stop();
        _graphDebounce = null;
        _graphWatch?.Dispose();
        _graphWatch = null;
        _graphWatchLifetime?.Cancel();
        _graphWatchLifetime?.Dispose();
        _graphWatchLifetime = null;
    }
}
