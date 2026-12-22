using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using Trex.Core.Runtime;
using Trex.Desktop.Ui;
using Avalonia.Controls;

namespace Trex.Desktop.Pages;

public sealed partial class WorkspacePanel
{
    private Func<Uri, CancellationToken, Task<bool>> _verifyLocalPreview = LocalPreviewDiscovery.VerifyAsync;
    private readonly HashSet<string> _checkingLocalPreviews = new(StringComparer.OrdinalIgnoreCase);
    private string? _browserSessionId;
    /// <summary>Offers an observed page. Observation never navigates or controls the provider's browser.</summary>
    public void OfferWebPreview(Uri uri)
    {
        if (!uri.IsAbsoluteUri || !PreviewPolicy.IsAllowedWebTab(uri) || uri.UserInfo.Length != 0) return;
        // A data endpoint an agent called (JSON, an oEmbed or API address) is not a page to look at: offering it shows raw text.
        if (IsDataEndpoint(uri)) return;
        if (uri.IsLoopback) uri = new UriBuilder(uri) { Query = "", Fragment = "" }.Uri;
        if (_pendingUrls.Count >= 8 || !_observedUrls.Add(uri.AbsoluteUri)) return;
        _pendingUrls.Add(uri);
        if (uri.IsLoopback)
            _localPreviewStatus[uri.AbsoluteUri] = null;
        RefreshBrowserOffers(); BuildStrip();
        // A page the agent serves on this computer opens by itself while the agent works, once it answers; the person can close or switch it freely.
        if (uri.IsLoopback && _workspace.IsRunning && _workspace.Settings.AutoPreviewCompletedArtifacts) _ = OpenLocalPreviewAsync(uri, _browserScope);
    }

    internal static bool IsDataEndpoint(Uri uri)
    {
        var path = uri.AbsolutePath;
        return path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || path.Contains("/oembed", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/youtubei/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A short label for an offered page: where it is, not the whole address (the address bar of an open tab shows that).</summary>
    internal static string OfferLabel(Uri uri)
    {
        var path = uri.AbsolutePath.Length > 1 ? uri.AbsolutePath : "";
        var text = uri.Host + (uri.IsDefaultPort ? "" : ":" + uri.Port) + path;
        return text.Length > 48 ? text[..47] + "…" : text;
    }

    private async Task OpenLocalPreviewAsync(Uri uri, int scope)
    {
        if (!_localPreviewStatus.ContainsKey(uri.AbsoluteUri) || !_checkingLocalPreviews.Add(uri.AbsoluteUri)) return;
        RefreshBrowserOffers();
        var available = false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            available = await _verifyLocalPreview(uri, timeout.Token).WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) { }
        catch (HttpRequestException) { }
        catch (Exception error) { _workspace.Core.Log.Error("local_preview_verify_failed", error); }
        finally
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                _checkingLocalPreviews.Remove(uri.AbsoluteUri);
                if (_browserScope != scope || !_localPreviewStatus.ContainsKey(uri.AbsoluteUri)) return;
                _localPreviewStatus[uri.AbsoluteUri] = available;
                RefreshBrowserOffers();
                if (available) OpenWeb(uri, observed: true);
            });
        }
    }

    /// <summary>What the browser shows while no page is open: one box to search or go to an address, instead of an empty panel.</summary>
    private readonly Border _browserStart = new() { Padding = new Thickness(24, 72, 24, 24) };

    private void BuildBrowserStart()
    {
        var box = new TextBox { PlaceholderText = WebPreview.SearchHint, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Stretch };
        Avalonia.Automation.AutomationProperties.SetName(box, "Browser: " + WebPreview.SearchHint);
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Enter || WebPreview.AddressOrSearch(box.Text) is not { } uri) return;
            e.Handled = true;
            if (OpenWeb(uri) is not null) box.Text = "";
            else _window.Toast("This page can't open here", "Only HTTPS websites and pages on this computer open in the side panel.", ToastKind.Info);
        };
        var icon = Kit.Icon(Icons.Globe, 28, "Text3Brush"); icon.HorizontalAlignment = HorizontalAlignment.Center;
        var title = Kit.Text("Browse beside your chat", "subtitle"); title.HorizontalAlignment = HorizontalAlignment.Center;
        var note = Kit.Text("Agents can read and use the pages you open here when you ask them to.", "small").WithAlignment(TextAlignment.Center);
        note.TextWrapping = TextWrapping.Wrap;
        _browserStart.Child = Kit.Column(12, icon, title, box, note);
        _browserStart.VerticalAlignment = VerticalAlignment.Top;
    }

    private void RefreshBrowserStart() => _browserStart.IsVisible = BrowserTabs().Count == 0;

    private void RefreshBrowserOffers()
    {
        _browserOffers.Children.Clear();
        // A page that is already open in a tab is not offered again: its address is in the address bar.
        var openPages = BrowserPages().Select(page => page.AbsoluteUri).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var offered = _pendingUrls.Where(uri => !openPages.Contains(uri.AbsoluteUri)).Take(8).ToList();
        _browserOffers.IsVisible = offered.Count > 0;
        foreach (var uri in offered)
        {
            var local = uri.IsLoopback;
            var verified = local ? _localPreviewStatus.GetValueOrDefault(uri.AbsoluteUri) : null;
            var checking = local && _checkingLocalPreviews.Contains(uri.AbsoluteUri);
            var status = !local ? "Observed URL · separate session" : verified switch
            {
                true => "Local HTTP responded · page rendering not yet checked",
                false => "Local server unavailable or rejected the check",
                _ => checking ? "Checking local server…" : "Check starts only when you open this preview",
            };
            var label = Kit.Text(OfferLabel(uri), "small");
            label.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
            label.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            ToolTip.SetTip(label, Trex.Core.Runtime.Redactor.ForSharing(uri.AbsoluteUri) + "\n" + status);
            var destination = $"{uri.Host}:{uri.Port}{uri.AbsolutePath}";
            var open = Kit.Button(checking ? "Checking…" : "Open Preview",
                () => { if (local) _ = OpenLocalPreviewAsync(uri, _browserScope); else OpenWeb(uri, observed: true); },
                "subtle", Icons.Eye);
            Avalonia.Automation.AutomationProperties.SetName(open, $"Open preview {destination}");
            ToolTip.SetTip(open, local
                ? "Checks this local server before opening it. T-Rex browser state remains separate."
                : "Opens in a separate T-Rex session. Provider cookies and live browser state are not shared.");
            open.IsEnabled = !checking;
            var actions = Kit.Row(2, open);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(8, 2) };
            row.Children.Add(label);
            Grid.SetColumn(actions, 1); row.Children.Add(actions);
            _browserOffers.Children.Add(row);
        }
    }

    private void ResetObservedPagesIfScopeChanged()
    {
        var id = _workspace.Session?.Id;
        if (_browserSessionId == id) return;
        _browserSessionId = id;
        ResetObservedPages();
    }

    private void ResetObservedPages()
    {
        _browserScope++;
        _pendingUrls.Clear(); _observedUrls.Clear(); _localPreviewStatus.Clear(); _checkingLocalPreviews.Clear();
        RefreshBrowserOffers();
    }
}
