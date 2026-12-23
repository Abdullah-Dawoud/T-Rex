using System.Text.Json;
using Trex.Core.Connections;

namespace Trex.Core.Spino;

/// <summary>
/// T-Rex's side panel as Spino can use it. Spino works the real computer, so pages open in the person's own browser; the panel is used
/// only when the person asks for a page inside T-Rex. Spino then works in it through the page itself (look, read, click, type).
/// </summary>
public interface ISpinoPanel
{
    /// <summary>False while there is nowhere to show a page (no window yet): pages then open in the person's browser.</summary>
    bool Available { get; }

    /// <summary>Opens a page in the side panel of the chat Spino is in now, and shows the panel.</summary>
    Task<string> OpenAsync(Uri address, CancellationToken cancellationToken);

    /// <summary>One action on the open page: look, read, click, type, key or scroll.</summary>
    Task<string> ActAsync(string action, string target, string text, bool submit, CancellationToken cancellationToken);
}

/// <summary>Spino's tools with T-Rex's side panel added: open_url opens there when it is asked to, and side_page works in it.</summary>
public sealed class SpinoPanelTools(ISpinoTools inner, ISpinoPanel panel) : ISpinoTools
{
    public const string PageTool = "side_page";

    private static readonly string[] Actions = ["look", "read", "click", "type", "key", "scroll"];

    public ISpinoTools Inner => inner;

    public async Task<JsonElement> CallAsync(string tool, object arguments, CancellationToken cancellationToken)
    {
        var args = arguments as JsonElement? ?? JsonSerializer.SerializeToElement(arguments);
        if (tool == "open_url" && panel.Available && InPanel(Text(args, "browser")))
        {
            var url = Text(args, "url").Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var address) && !Uri.TryCreate("https://" + url, UriKind.Absolute, out address))
                return Answer(new { ok = false, error = "That is not a web address." });
            if (address.Scheme is not ("http" or "https"))
                return Answer(new { ok = false, error = "Only http and https pages open." });
            var said = await panel.OpenAsync(address, cancellationToken).ConfigureAwait(false);
            // The panel can't show this address (the browser switch is off, or the address isn't allowed there): the person's browser does.
            if (said.StartsWith("Refused", StringComparison.Ordinal))
                return await inner.CallAsync(tool, JsonSerializer.SerializeToElement(new { url = address.AbsoluteUri }), cancellationToken).ConfigureAwait(false);
            return Answer(new
            {
                ok = true, opened = "T-Rex's side panel", url = address.AbsoluteUri, note = said,
                next = "Work in it with side_page: look lists what can be clicked or typed in, read gives the page's text.",
            });
        }
        if (tool == PageTool)
        {
            if (!panel.Available) return Answer(new { ok = false, error = "No page is open in the side panel. open_url with browser \"panel\" opens one there." });
            var action = Text(args, "action").Trim().ToLowerInvariant();
            if (!Actions.Contains(action)) return Answer(new { ok = false, error = "action is one of: " + string.Join(", ", Actions) + "." });
            var submit = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("submit", out var s) && s.ValueKind == JsonValueKind.True;
            var said = await panel.ActAsync(action, Text(args, "target"), Text(args, "text"), submit, cancellationToken).ConfigureAwait(false);
            var failed = said.StartsWith("No visible element", StringComparison.Ordinal) || said.StartsWith("Refused", StringComparison.Ordinal)
                || said.StartsWith("The page is not ready", StringComparison.Ordinal) || said.StartsWith("Unknown action", StringComparison.Ordinal);
            return Answer(failed ? new { ok = false, error = said } : (object)new { ok = true, result = said });
        }
        return await inner.CallAsync(tool, arguments, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<McpToolDescription>> ListToolsAsync(CancellationToken cancellationToken)
    {
        var listed = await inner.ListToolsAsync(cancellationToken).ConfigureAwait(false);
        var tools = listed.Select(tool => tool.Name != "open_url" ? tool : tool with
        {
            Description = "Open an http or https web address in the person's own browser. Pass browser (\"chrome\", \"edge\", \"firefox\") when they name "
                + "one, and \"panel\" only when they ask to see the page inside T-Rex's side panel.",
        }).ToList();
        if (listed.Count > 0 && tools.All(tool => tool.Name != PageTool))
            tools.Add(new McpToolDescription(PageTool,
                "Only for a page the person asked to open in T-Rex's side panel: look (numbered list of what can be clicked or typed in), read (the page's text), "
                + "click target (a number from look, or the visible words), type text into target (submit presses Enter after), key (Enter, Tab, Escape…), "
                + "scroll (down, up, top, bottom). Never types into a password field.",
                """{"type":"object","properties":{"action":{"type":"string","enum":["look","read","click","type","key","scroll"]},"target":{"type":"string","description":"A number from look, or the element's visible words; for scroll: down, up, top or bottom."},"text":{"type":"string","description":"What to type, or the key to press."},"submit":{"type":"boolean","description":"Press Enter after typing."}},"required":["action"]}"""));
        return tools;
    }

    public void Stop() => inner.Stop();

    public ValueTask DisposeAsync() => inner.DisposeAsync();

    internal static bool InPanel(string browser)
    {
        return browser.Trim().ToLowerInvariant() is "panel" or "side panel" or "sidepanel";
    }

    private static string Text(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static JsonElement Answer(object value) => JsonSerializer.SerializeToElement(value);
}
