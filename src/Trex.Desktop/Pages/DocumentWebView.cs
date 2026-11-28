using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Pages;

/// <summary>
/// Real document pages in the side panel. A PDF opens in the embedded browser's own PDF viewer. A Word file is converted to formatted HTML
/// (headings, bold, italic, underline, lists, tables, right-to-left paragraphs) and shown the same way. Neither is dumped as plain text.
/// </summary>
internal static class DocumentWebView
{
    /// <summary>Off only in headless tests, where no real browser engine exists; the text preview is then the fallback.</summary>
    internal static bool UseNativeView { get; set; } = true;

    public static bool CanRender(string path) => UseNativeView && Path.GetExtension(path).ToLowerInvariant() is ".pdf" or ".docx";

    /// <summary>Builds a web view showing the file, or throws when the embedded browser is unavailable (the caller then falls back to text).</summary>
    public static Control Create(string path, string cacheRoot)
    {
        var uri = Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase) ? new Uri(WriteHtml(path, cacheRoot)) : new Uri(Path.GetFullPath(path));
        var view = new NativeWebView { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, MinHeight = 320 };
        view.EnvironmentRequested += (_, e) =>
        {
            if (e is WindowsWebView2EnvironmentRequestedEventArgs windows) windows.UserDataFolder = Path.Combine(cacheRoot, "webview");
        };
        // Only the document itself may load: no navigation away, no new windows.
        view.NavigationStarted += (_, e) => { if (e.Request is { } target && !target.Equals(uri) && !target.IsFile) e.Cancel = true; };
        view.NewWindowRequested += (_, e) => e.Handled = true;
        view.Navigate(uri);
        AutomationProperties(view, "Document preview: " + Path.GetFileName(path));
        return view;
    }

    private static void AutomationProperties(Control control, string name) => Avalonia.Automation.AutomationProperties.SetName(control, name);

    private static string WriteHtml(string docx, string cacheRoot)
    {
        var folder = Path.Combine(cacheRoot, "document-preview");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(docx) + File.GetLastWriteTimeUtc(docx).Ticks)))[..16] + ".html");
        if (!File.Exists(target)) File.WriteAllText(target, DocxToHtml(docx), new UTF8Encoding(false));
        return target;
    }

    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    /// <summary>Converts the text, basic formatting, lists and tables of a .docx to a standalone HTML page. Images and macros are never read.</summary>
    public static string DocxToHtml(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException("This Word file has no document body.");
        if (entry.Length > 24 * 1024 * 1024) throw new InvalidDataException("This Word file is too large to preview.");
        XDocument document;
        using (var stream = entry.Open()) document = XDocument.Load(stream, LoadOptions.None);
        var body = document.Root?.Element(W + "body") ?? throw new InvalidDataException("This Word file has no document body.");
        var html = new StringBuilder();
        html.Append("<!doctype html><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">")
            .Append("<style>body{font:16px/1.7 'Segoe UI','Noto Naskh Arabic',Tahoma,sans-serif;max-width:820px;margin:32px auto;padding:0 24px;color:#1b1f24;background:#fff}")
            .Append("h1,h2,h3{line-height:1.3}table{border-collapse:collapse;margin:12px 0}td,th{border:1px solid #c9ced6;padding:6px 10px;vertical-align:top}")
            .Append("p{margin:0 0 .8em}[dir=rtl]{font-size:1.08em;line-height:1.9}li{margin:.2em 0}</style><body>");
        var budget = 400_000;
        foreach (var block in body.Elements())
        {
            if (html.Length > budget) { html.Append("<p><em>The preview stops here. Open the file to read the rest.</em></p>"); break; }
            if (block.Name == W + "p") Paragraph(block, html);
            else if (block.Name == W + "tbl") Table(block, html);
        }
        return html.Append("</body>").ToString();
    }

    private static void Paragraph(XElement paragraph, StringBuilder html)
    {
        var properties = paragraph.Element(W + "pPr");
        var style = properties?.Element(W + "pStyle")?.Attribute(W + "val")?.Value ?? "";
        var rtl = properties?.Element(W + "bidi") is not null;
        var tag = style.StartsWith("Heading1", StringComparison.OrdinalIgnoreCase) || style.Equals("Title", StringComparison.OrdinalIgnoreCase) ? "h1"
            : style.StartsWith("Heading2", StringComparison.OrdinalIgnoreCase) ? "h2" : style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) ? "h3" : "p";
        var listed = properties?.Element(W + "numPr") is not null;
        var content = new StringBuilder();
        foreach (var run in paragraph.Descendants(W + "r"))
        {
            var text = new StringBuilder();
            foreach (var part in run.Elements())
            {
                if (part.Name == W + "t") text.Append(WebUtility.HtmlEncode(part.Value));
                else if (part.Name == W + "tab") text.Append("&emsp;");
                else if (part.Name == W + "br") text.Append("<br>");
            }
            if (text.Length == 0) continue;
            var run_properties = run.Element(W + "rPr");
            var value = text.ToString();
            if (run_properties?.Element(W + "b") is { } bold && bold.Attribute(W + "val")?.Value != "0") value = "<strong>" + value + "</strong>";
            if (run_properties?.Element(W + "i") is { } italic && italic.Attribute(W + "val")?.Value != "0") value = "<em>" + value + "</em>";
            if (run_properties?.Element(W + "u") is { } underline && underline.Attribute(W + "val")?.Value != "none") value = "<u>" + value + "</u>";
            if (run_properties?.Element(W + "rtl") is not null) rtl = true;
            content.Append(value);
        }
        var direction = rtl ? " dir=\"rtl\"" : "";
        if (content.Length == 0) { html.Append("<p>&nbsp;</p>"); return; }
        if (listed) html.Append("<p").Append(direction).Append(">&bull; ").Append(content).Append("</p>");
        else html.Append('<').Append(tag).Append(direction).Append('>').Append(content).Append("</").Append(tag).Append('>');
    }

    private static void Table(XElement table, StringBuilder html)
    {
        html.Append("<table>");
        foreach (var row in table.Elements(W + "tr"))
        {
            html.Append("<tr>");
            foreach (var cell in row.Elements(W + "tc"))
            {
                html.Append("<td>");
                foreach (var paragraph in cell.Elements(W + "p")) Paragraph(paragraph, html);
                html.Append("</td>");
            }
            html.Append("</tr>");
        }
        html.Append("</table>");
    }
}
