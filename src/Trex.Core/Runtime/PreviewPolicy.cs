namespace Trex.Core.Runtime;

/// <summary>What the embedded web preview may load: files inside the previewed folder, and http(s) servers on this computer.</summary>
public static class PreviewPolicy
{
    /// <summary>User-opened web tabs may visit HTTPS sites. Local preview keeps its stricter policy.</summary>
    public static bool IsAllowedWebTab(Uri uri) => uri.AbsoluteUri == "about:blank" ||
        uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;

    /// <summary>
    /// Why a web tab may not load this address under the current Browser and Network switches, or null when it may. Checked on every
    /// navigation, so turning a switch off stops a tab that is already open. With Browser off nothing loads; with Network off only
    /// pages on this computer load.
    /// </summary>
    public static string? WebTabRefusal(Uri uri, bool browser, bool network)
    {
        if (uri.AbsoluteUri == "about:blank") return null;
        if (!browser) return "The Browser switch is off, so this tab does not load pages. Turn Browser on in Settings to use it.";
        if (!IsAllowedWebTab(uri)) return "Only HTTPS websites and pages on this computer can open in this tab. Use Open in your browser for this address.";
        if (!network && !uri.IsLoopback) return "The Network switch is off, so this tab does not load websites. Pages on this computer still open; turn Network on in Settings for websites.";
        return null;
    }

    public static bool IsAllowed(Uri uri, string? root)
    {
        if (uri.Scheme == "about") return uri.AbsoluteUri == "about:blank";
        if (uri.IsFile)
        {
            if (root is null) return false;
            var path = Path.GetFullPath(uri.LocalPath);
            var full = Path.GetFullPath(root);
            var folder = full.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(folder, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) return false;
            // A path that only starts with the folder is not enough: a link inside the project can point at a protected file or anywhere else, so
            // the same rule the preview server applies decides here too. A link below the folder is never followed.
            return Orchestration.OutsideReadPolicy.LinkBelow(full, path) is null;
        }
        return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && (uri.IsLoopback || uri.Host == "localhost");
    }
}
