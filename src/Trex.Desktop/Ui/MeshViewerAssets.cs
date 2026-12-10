using System.Reflection;

namespace Trex.Desktop.Ui;

/// <summary>
/// The bundled 3D viewer: one page and the scripts it loads, carried inside the app so it needs no network and no CDN. The web engine
/// only runs a page's own scripts when the page is served over http, so they are written once per build into the app's cache folder
/// and the loopback server serves them from there.
/// </summary>
internal static class MeshViewerAssets
{
    private const string Prefix = "mesh-viewer/";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string? _extracted;

    /// <summary>The folder holding this build's viewer, written out on first use.</summary>
    public static async Task<string> EnsureAsync(string cacheRoot, CancellationToken token)
    {
        if (_extracted is { } ready && File.Exists(Path.Combine(ready, "viewer.html"))) return ready;
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_extracted is { } again && File.Exists(Path.Combine(again, "viewer.html"))) return again;
            var assembly = typeof(MeshViewerAssets).Assembly;
            var names = assembly.GetManifestResourceNames().Where(name => name.StartsWith(Prefix, StringComparison.Ordinal)).ToArray();
            if (names.Length == 0) throw new InvalidOperationException("This build of T-Rex carries no 3D viewer.");
            // One folder per build: a newer page never reads a script an older extraction left behind.
            var root = Path.Combine(cacheRoot, "mesh-viewer", assembly.ManifestModule.ModuleVersionId.ToString("N"));
            Directory.CreateDirectory(root);
            foreach (var name in names)
            {
                token.ThrowIfCancellationRequested();
                var relative = name[Prefix.Length..].Replace('\\', '/');
                var target = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var source = assembly.GetManifestResourceStream(name)!;
                if (File.Exists(target) && new FileInfo(target).Length == source.Length) continue;
                using var file = File.Create(target);
                await source.CopyToAsync(file, token).ConfigureAwait(false);
            }
            if (!File.Exists(Path.Combine(root, "viewer.html"))) throw new InvalidOperationException("The bundled 3D viewer is incomplete.");
            Prune(cacheRoot, root);
            _extracted = root;
            return root;
        }
        finally { Gate.Release(); }
    }

    /// <summary>
    /// The file names the viewer carries, in the layout the page is served from, for the test that every one of them is really in this
    /// build. The project file builds the embedded name from %(RecursiveDir), which is '\'-separated on Windows, so the names are
    /// normalized here: the viewer's own layout is "vendor/three.module.js" on every system, and the extraction below writes that.
    /// </summary>
    internal static string[] Names() => typeof(MeshViewerAssets).Assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
        .Select(name => name.Replace('\\', '/'))
        .ToArray();

    /// <summary>Viewer folders from earlier builds are removed once a newer one is in place; nothing outside that folder is touched.</summary>
    private static void Prune(string cacheRoot, string keep)
    {
        try
        {
            var parent = Path.GetDirectoryName(keep);
            if (parent is null || !Directory.Exists(parent)) return;
            foreach (var folder in Directory.EnumerateDirectories(parent))
                if (!string.Equals(folder, keep, StringComparison.Ordinal))
                    try { Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
