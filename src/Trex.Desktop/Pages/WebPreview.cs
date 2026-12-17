using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;

namespace Trex.Desktop.Pages;

/// <summary>
/// Embedded web preview for HTML files and local dev servers, using the
/// system web engine (WebView2 on Windows, WKWebView on macOS, WebKitGTK on
/// Linux). Only files inside the previewed folder and addresses on this
/// computer load in local preview mode. User browser tabs allow HTTPS sites.
/// Unsupported navigation and engine failures require an explicit external action.
/// </summary>
public sealed class WebPreview : UserControl
{
    private readonly MainWindow _window;
    private readonly bool _browseWeb;
    private readonly Func<NativeWebView> _createView;
    private readonly Border _host = new();
    private readonly TextBlock _status = Kit.Text("", "caption");
    private readonly TextBox _address = new() { PlaceholderText = "http://localhost:5173", MinWidth = 160 };
    private NativeWebView? _view;
    private Uri? _current;
    private string? _root;

    public WebPreview(MainWindow window, bool browseWeb = false, bool agentObserved = false, Func<NativeWebView>? createView = null)
    {
        _window = window;
        _browseWeb = browseWeb;
        _createView = createView ?? (() => new NativeWebView());
        if (browseWeb) _address.PlaceholderText = "https://example.com";
        Avalonia.Automation.AutomationProperties.SetName(_address, "Preview address");
        _address.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) GoToAddress(); };
        var back = Kit.IconButton(Icons.Chevron, "Back", () => _view?.GoBack());
        var forward = Kit.IconButton(Icons.Chevron, "Forward", () => _view?.GoForward());
        forward.RenderTransform = new RotateTransform(180);
        var reload = Kit.IconButton(Icons.Refresh, "Reload", () => { if (_current is { } uri) Show(uri, _root); });
        var external = Kit.IconButton(Icons.External, "Open in your browser", OpenExternally);
        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto"),
            ColumnSpacing = 2,
            Margin = new Thickness(6, 4),
        };
        bar.Children.Add(back);
        Grid.SetColumn(forward, 1); bar.Children.Add(forward);
        Grid.SetColumn(reload, 2); bar.Children.Add(reload);
        _address.Margin = new Thickness(4, 0);
        _address.VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center;
        Grid.SetColumn(_address, 3); bar.Children.Add(_address);
        Grid.SetColumn(external, 4); bar.Children.Add(external);
        _status.TextWrapping = TextWrapping.NoWrap;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        // One address bar only: the status line shows up only when there is something to say (loading, an error), never the URL again.
        _status.IsVisible = false;
        _status.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) _status.IsVisible = !string.IsNullOrEmpty(_status.Text); };
        Avalonia.Automation.AutomationProperties.SetLiveSetting(_status, Avalonia.Automation.AutomationLiveSetting.Polite);
        var layout = new DockPanel();
        _status.Margin = new Thickness(8, 0, 8, 4);
        var top = Kit.Column(2, bar, _status);
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        layout.Children.Add(_host);
        Content = layout;
        // A native web view draws above T-Rex's own overlays, so it hides while a dialog or the command palette is open.
        // The window outlives every preview, so the subscriptions last only while this preview is shown (like the other pages).
        AttachedToVisualTree += (_, _) =>
        {
            _window.Dialogs.PropertyChanged += OverlayChanged;
            _window.Palette.PropertyChanged += OverlayChanged;
            UpdateOverlay();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _window.Dialogs.PropertyChanged -= OverlayChanged;
            _window.Palette.PropertyChanged -= OverlayChanged;
        };
    }

    private void OverlayChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty) UpdateOverlay();
    }

    public Uri? Current => _current;

    /// <summary>The visible text of the page (at most 20,000 characters), or null when no page is loaded.</summary>
    public async Task<string?> ReadTextAsync()
    {
        if (_view is null) return null;
        var raw = await _view.InvokeScript("document.body ? document.body.innerText : ''").ConfigureAwait(true);
        if (string.IsNullOrEmpty(raw)) return "";
        var text = raw.Length > 1 && raw[0] == '"' ? System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? "" : raw;
        return text.Length > 20_000 ? text[..20_000] : text;
    }

    /// <summary>The title of the page.</summary>
    public async Task<string> ReadTitleAsync()
    {
        if (_view is null) return "";
        var raw = await _view.InvokeScript("document.title").ConfigureAwait(true) ?? "";
        return raw.Length > 1 && raw[0] == '"' ? System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? "" : raw;
    }

    /// <summary>
    /// Hands the page one small action (look, click, type, key, scroll) and returns its short answer. The script works on the page's own elements,
    /// so it needs no pixel positions and no extra software. Never types into a password field.
    /// </summary>
    public async Task<string> ActAsync(string action, string target = "", string text = "", bool submit = false)
    {
        if (_view is null) return "The page is not ready.";
        var payload = System.Text.Json.JsonSerializer.Serialize(new { action, target, text, submit });
        var raw = await _view.InvokeScript("(" + PageActionScript + ")(" + payload + ")").ConfigureAwait(true) ?? "";
        return raw.Length > 1 && raw[0] == '"' ? System.Text.Json.JsonSerializer.Deserialize<string>(raw) ?? "" : raw;
    }

    private const string PageActionScript = """
        function (a) {
          const vis = e => { const r = e.getBoundingClientRect(), st = getComputedStyle(e); return r.width > 2 && r.height > 2 && st.visibility !== 'hidden' && st.display !== 'none'; };
          const label = e => ((e.getAttribute('aria-label') || e.innerText || e.value || e.placeholder || e.title || e.alt || e.name || '') + '').replace(/\s+/g, ' ').trim().slice(0, 50);
          // The agent's mouse: a pointer that glides to what it works on, with two or three words saying what it is doing. It stays on the page.
          const mark = (el, words) => {
            let c = document.getElementById('trex-cursor');
            if (!c) {
              c = document.createElement('div'); c.id = 'trex-cursor';
              c.style.cssText = 'position:fixed;left:40px;top:40px;z-index:2147483647;pointer-events:none;transition:left .45s ease,top .45s ease;font:12px Segoe UI,sans-serif';
              c.innerHTML = '<svg width="22" height="22" viewBox="0 0 24 24" style="display:block;filter:drop-shadow(0 1px 2px rgba(0,0,0,.5))"><path d="M4 2l16 9-7 2-3 7z" fill="#6c63ff" stroke="#fff" stroke-width="1.5"/></svg><div id="trex-cursor-label" style="margin:2px 0 0 16px;padding:2px 8px;border-radius:9px;background:#6c63ff;color:#fff;white-space:nowrap"></div>';
              document.documentElement.appendChild(c);
            }
            if (el) { const r = el.getBoundingClientRect(); c.style.left = Math.max(0, r.x + Math.min(r.width / 2, 40)) + 'px'; c.style.top = Math.max(0, r.y + r.height / 2) + 'px'; }
            const l = document.getElementById('trex-cursor-label'); l.textContent = words; l.style.display = 'block';
            clearTimeout(window.__trexCursorTimer); window.__trexCursorTimer = setTimeout(() => { l.style.display = 'none'; }, 3500);
          };
          const sel = 'a[href],button,input,textarea,select,summary,[role=button],[role=link],[role=tab],[role=menuitem],[role=checkbox],[contenteditable=true],[onclick],[tabindex]:not([tabindex="-1"])';
          const all = () => [...document.querySelectorAll(sel)].filter(vis);
          const find = t => {
            const list = all();
            if (/^\d+$/.test(t)) return document.querySelector('[data-trex-id="' + t + '"]') || null;
            const low = (t || '').toLowerCase();
            return list.find(e => label(e).toLowerCase() === low) || list.find(e => label(e).toLowerCase().includes(low)) || null;
          };
          if (a.action === 'look') {
            mark(null, 'Looking at the page');
            let n = 0; const out = [];
            for (const e of all()) {
              if (out.length >= 40) break;
              e.setAttribute('data-trex-id', String(++n));
              const kind = (e.tagName + (e.type ? ':' + e.type : '')).toLowerCase();
              out.push(n + ' ' + kind + ' ' + (label(e) || '(no label)'));
            }
            return out.length ? out.join('\n') : 'No clickable or typeable elements are visible.';
          }
          if (a.action === 'scroll') {
            mark(null, 'Scrolling');
            const d = a.target === 'up' ? -1 : a.target === 'top' ? -1e6 : a.target === 'bottom' ? 1e6 : 1;
            window.scrollBy({ top: d * Math.round(window.innerHeight * 0.8), behavior: 'instant' });
            return 'Scrolled ' + (a.target || 'down') + '. Position ' + Math.round(window.scrollY) + ' of ' + Math.round(document.documentElement.scrollHeight);
          }
          if (a.action === 'key') {
            mark(document.activeElement, 'Pressing ' + (a.text || 'Enter'));
            const e = document.activeElement || document.body;
            const key = a.text || 'Enter';
            for (const t of ['keydown', 'keypress', 'keyup']) e.dispatchEvent(new KeyboardEvent(t, { key, bubbles: true, cancelable: true }));
            if (key === 'Enter' && e.form) { try { e.form.requestSubmit(); } catch (x) { e.form.submit(); } }
            return 'Pressed ' + key + ' on ' + e.tagName.toLowerCase() + '.';
          }
          const el = find(a.target);
          if (!el) return 'No visible element matches "' + a.target + '". Call browser_look to list what is on the page.';
          el.scrollIntoView({ block: 'center', behavior: 'instant' });
          mark(el, a.action === 'click' ? 'Clicking ' + (label(el) || 'here').slice(0, 24) : 'Typing');
          if (a.action === 'click') {
            const r = el.getBoundingClientRect(), o = { bubbles: true, cancelable: true, view: window, clientX: r.x + r.width / 2, clientY: r.y + r.height / 2 };
            for (const t of ['pointerover', 'mouseover', 'pointerdown', 'mousedown']) el.dispatchEvent(new MouseEvent(t, o));
            el.focus && el.focus();
            for (const t of ['pointerup', 'mouseup']) el.dispatchEvent(new MouseEvent(t, o));
            el.click();
            return 'Clicked ' + el.tagName.toLowerCase() + ' "' + label(el) + '".';
          }
          if (a.action === 'type') {
            if ((el.type || '').toLowerCase() === 'password') return 'Refused: T-Rex never types into a password field. Ask the person to type it.';
            el.focus();
            if (el.isContentEditable) { document.execCommand('selectAll'); document.execCommand('insertText', false, a.text); }
            else {
              const proto = el.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
              const set = Object.getOwnPropertyDescriptor(proto, 'value'); set && set.set ? set.set.call(el, a.text) : (el.value = a.text);
              el.dispatchEvent(new Event('input', { bubbles: true })); el.dispatchEvent(new Event('change', { bubbles: true }));
            }
            if (a.submit) { for (const t of ['keydown', 'keypress', 'keyup']) el.dispatchEvent(new KeyboardEvent(t, { key: 'Enter', bubbles: true })); if (el.form) { try { el.form.requestSubmit(); } catch (x) { el.form.submit(); } } }
            return 'Typed into ' + el.tagName.toLowerCase() + ' "' + label(el) + '"' + (a.submit ? ' and pressed Enter.' : '.');
          }
          return 'Unknown action.';
        }
        """;

    public static bool IsAllowed(Uri uri, string? root) => Trex.Core.Runtime.PreviewPolicy.IsAllowed(uri, root);
    private bool Allowed(Uri uri, string? root) => _browseWeb ? WebTabRefusal(uri) is null : IsAllowed(uri, root);

    /// <summary>The refusal for a browser-tab address under the live Browser and Network switches, read at each navigation.</summary>
    private string? WebTabRefusal(Uri uri)
    {
        var permissions = _window.Workspace.Settings.Permissions;
        return Trex.Core.Runtime.PreviewPolicy.WebTabRefusal(uri, permissions.Browser, permissions.Network);
    }

    /// <summary>Loads a local HTML file (its folder may be read) or a local server address.</summary>
    public void Show(Uri uri, string? root)
    {
        _root = root;
        _current = uri;
        _pendingExternal = null;
        _address.Text = AddressText(uri);
        if (!Allowed(uri, root)) { Blocked(uri); return; }
        try
        {
            if (_view is null)
            {
                _view = _createView();
                _view.HorizontalAlignment = HorizontalAlignment.Stretch;
                _view.VerticalAlignment = VerticalAlignment.Stretch;
                _view.EnvironmentRequested += (_, e) =>
                {
                    // T-Rex owns this profile; provider-native profiles are never imported or controlled.
                    if (e is WindowsWebView2EnvironmentRequestedEventArgs windows)
                        windows.UserDataFolder = Path.Combine(_window.Workspace.Core.Platform.Paths.CacheRoot, "webview");
                };
                _view.NavigationStarted += (_, e) =>
                {
                    if (e.Request is { } target)
                    {
                        if (!Allowed(target, _root)) { e.Cancel = true; Blocked(target); }
                        else { _current = target; _address.Text = AddressText(target); _status.Text = "Loading…"; }
                    }
                };
                _view.NewWindowRequested += (_, e) =>
                {
                    e.Handled = true;
                    if (e.Request is { } target)
                    {
                        if (_browseWeb && Allowed(target, _root)) Show(target, null);
                        else Blocked(target);
                    }
                };
                _view.NavigationCompleted += (_, e) =>
                {
                    // A navigation T-Rex cancelled also ends as "not successful": keep the explanation.
                    if (_pendingExternal is not null) return;
                    NavigationFinished(e.IsSuccess);
                };
                _host.Child = _view;
            }
            _status.Text = "Loading…";
            _view.Navigate(uri);
        }
        catch (Exception ex)
        {
            _window.Workspace.Core.Log.Error("web_preview_failed", ex);
            Unavailable();
            _status.Text = "Embedded browser unavailable. Retry here or choose Open in your browser.";
        }
        UpdateOverlay();
    }

    /// <summary>What the address bar shows: a web or local-server address, and nothing for a file on this computer (never its full path).</summary>
    internal static string AddressText(Uri uri) => uri.IsFile ? "" : uri.AbsoluteUri;

    private void NavigationFinished(bool success) => _status.Text = success ? ""
        : _browseWeb ? "This page did not load here. Retry or choose Open in your browser."
        : "The page did not load. Is the file or server still there?";

    private static string Describe(Uri? uri) => uri is null ? "" : uri.IsFile ? Path.GetFileName(uri.LocalPath) + " (file on this computer)" : uri.AbsoluteUri;

    private void GoToAddress()
    {
        var text = (_address.Text ?? "").Trim();
        if (text.Length == 0) return;
        if (!text.Contains("://", StringComparison.Ordinal)) text = (_browseWeb ? "https://" : "http://") + text;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri)) Show(uri, _root);
        else _status.Text = "Enter an address such as http://localhost:5173.";
    }

    private void Blocked(Uri target)
    {
        _status.Text = _browseWeb
            ? WebTabRefusal(target) ?? "Only HTTPS websites and pages on this computer can open in this tab. Use Open in your browser for this address."
            : $"The preview only shows files from this folder and servers on this computer. {target.Host} was not opened here; use Open in your browser.";
        _pendingExternal = target;
    }

    private Uri? _pendingExternal;

    private void OpenExternally()
    {
        var target = _pendingExternal ?? _current;
        _pendingExternal = null;
        if (target is null) return;
        try
        {
            if (target.IsFile) _window.Workspace.Core.Platform.OpenPath(target.LocalPath);
            else _window.Workspace.Core.Platform.OpenUrl(target);
        }
        catch (Exception ex) { _window.Toast("Could not open it", ex.Message, ToastKind.Error); }
    }

    private void Unavailable()
    {
        _view = null;
        var help = OperatingSystem.IsWindows() ? "Install the Microsoft Edge WebView2 Runtime (free, from Microsoft) to preview pages here."
            : OperatingSystem.IsLinux() ? "Install WebKitGTK (for example the libwebkit2gtk-4.1 package) to preview pages here."
            : "The system web view could not start.";
        _host.Child = Kit.Text("This computer has no web view T-Rex can use. " + help + " Open in your browser works without it.", "small");
        ((TextBlock)_host.Child).TextWrapping = TextWrapping.Wrap;
        _status.Text = "";
    }

    private void UpdateOverlay()
    {
        if (_view is not null) _view.IsVisible = !_window.Dialogs.IsVisible && !_window.Palette.IsVisible;
    }
}
