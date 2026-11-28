using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Trex.Core.Attachments;

public sealed record FilePreview(bool Supported, AttachmentKind Kind, string Text, string Limitation, long Size, bool Truncated = false);

/// <summary>Local, bounded, read-only previews. Never executes document code or follows external resources.</summary>
public static class FilePreviewService
{
    public const int MaxTextChars = 120_000;
    public const int MaxXmlChars = 2_000_000;
    public const long MaxPreviewBytes = 32 * 1024 * 1024;
    private static readonly SemaphoreSlim Workers = new(2);

    public static async Task<FilePreview> LoadAsync(string path, CancellationToken token)
    {
        await Workers.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => Load(path, token), token).ConfigureAwait(false); }
        finally { Workers.Release(); }
    }

    private static FilePreview Load(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var kind = AttachmentService.Classify(path);
        var size = 0L;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return new(false, kind, "", "File no longer exists.", size);
            Trex.Core.Memory.MemorySelectedFiles.DemandRegular(path);
            size = info.Length;
            if (size > MaxPreviewBytes) return new(false, kind, "", "Preview size limit is 32 MB. Open externally to inspect the complete file.", size);
            if (kind == AttachmentKind.Image) return new(true, kind, "", "Static preview; animation is not played. Large images are downsampled for bounded memory.", size);
            if (kind == AttachmentKind.Office)
            {
                var text = AttachmentService.ExtractOfficeText(path, token);
                return Bounded(kind, text, "Text/value subset only: no formatting, drawings, formula evaluation, macros, embedded objects, or external links. Cached spreadsheet values may be stale.", size);
            }
            if (kind == AttachmentKind.Pdf)
                return Bounded(kind, PdfText(path, token), "PDF text subset only: literal text from uncompressed or Flate streams. No layout, OCR, font maps, encryption, annotations, or embedded actions. Missing text does not mean an empty PDF. Open externally for full fidelity.", size);
            if (kind == AttachmentKind.Text)
            {
                using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var chars = new char[MaxTextChars + 1];
                var count = 0;
                while (count < chars.Length)
                {
                    token.ThrowIfCancellationRequested();
                    var read = reader.Read(chars, count, Math.Min(4096, chars.Length - count));
                    if (read == 0) break;
                    count += read;
                }
                var text = new string(chars, 0, Math.Min(count, MaxTextChars));
                if (text.Contains('\0')) return new(false, kind, "", "Binary content is not a supported text preview.", size);
                if (Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase))
                {
                    if (count > MaxTextChars) return new(false, kind, "", "SVG source exceeds safe preview limit.", size);
                    ValidateSvg(text);
                    return new(true, kind, text, "Validated SVG source only. Vector rendering is unavailable; no scripts, links, external references, or animation execute.", size);
                }
                return new(true, kind, text, count > MaxTextChars ? "Truncated at 120,000 characters. Read-only preview; open externally for full content." : "Read-only text preview. Content is not executed.", size, count > MaxTextChars);
            }
            return new(false, kind, "", "No safe preview for this format. Open externally in a trusted application.", size);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or UnauthorizedAccessException or ArgumentException or RegexMatchTimeoutException)
        {
            return new(false, kind, "", "Preview refused: " + ex.Message, size);
        }
    }

    private static FilePreview Bounded(AttachmentKind kind, string text, string limitation, long size) =>
        new(true, kind, text[..Math.Min(text.Length, MaxTextChars)], limitation + (text.Length > MaxTextChars ? " Preview truncated at 120,000 characters." : ""), size, text.Length > MaxTextChars);

    private static void ValidateSvg(string source)
    {
        using var reader = XmlReader.Create(new StringReader(source), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxTextChars });
        var doc = XDocument.Load(reader);
        if (doc.Root?.Name.LocalName != "svg") throw new InvalidDataException("Invalid SVG root.");
        foreach (var element in doc.Descendants())
        {
            if (element.Name.LocalName is "script" or "foreignObject" or "image" or "use" or "style" or "animate" or "set" or "a") throw new InvalidDataException("Unsafe SVG active content or references.");
            foreach (var attribute in element.Attributes())
                if (attribute.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase) || attribute.Name.LocalName is "href" or "src" || attribute.Value.Contains("url(", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unsafe SVG event or external reference.");
        }
    }

    private static string PdfText(string path, CancellationToken token)
    {
        // This deliberately limited reader never launches PDF JavaScript, attachments or external URI actions.
        // A short input bound also limits regex work and compressed stream discovery allocations.
        if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new InvalidDataException("PDF text preview limit is 8 MB.");
        var input = Encoding.Latin1.GetString(File.ReadAllBytes(path));
        if (!input.StartsWith("%PDF-", StringComparison.Ordinal)) throw new InvalidDataException("Invalid PDF signature.");
        if (input.Contains("/Encrypt", StringComparison.Ordinal)) throw new InvalidDataException("Encrypted PDF requires a trusted external viewer.");
        var result = new StringBuilder();
        var streams = Regex.Matches(input, @"(?s)<<(?<dict>[^<>]{0,8192})>>\s*stream\r?\n(?<body>.*?)\r?\nendstream", RegexOptions.None, TimeSpan.FromSeconds(1));
        foreach (Match stream in streams.Take(32))
        {
            token.ThrowIfCancellationRequested();
            var data = stream.Groups["body"].Value;
            var dict = stream.Groups["dict"].Value;
            if (dict.Contains("/Filter", StringComparison.Ordinal))
            {
                if (!dict.Contains("/FlateDecode", StringComparison.Ordinal)) continue;
                using var compressed = new MemoryStream(Encoding.Latin1.GetBytes(data));
                using var inflater = new ZLibStream(compressed, CompressionMode.Decompress);
                using var decoded = new MemoryStream();
                var buffer = new byte[4096];
                int length;
                while ((length = inflater.Read(buffer)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (decoded.Length + length > MaxXmlChars) throw new InvalidDataException("PDF decompression limit reached.");
                    decoded.Write(buffer, 0, length);
                }
                data = Encoding.Latin1.GetString(decoded.ToArray());
            }
            foreach (Match section in Regex.Matches(data, @"(?s)\bBT\b(.*?)\bET\b", RegexOptions.None, TimeSpan.FromSeconds(1)))
            foreach (Match literal in Regex.Matches(section.Groups[1].Value, @"\((?<text>(?:\\.|[^()\\]){0,120000})\)", RegexOptions.None, TimeSpan.FromSeconds(1)))
            {
                token.ThrowIfCancellationRequested();
                result.AppendLine(Regex.Replace(literal.Groups["text"].Value, @"\\([nrtbf()\\])", m => m.Groups[1].Value switch { "n" => "\n", "r" => "\r", "t" => "\t", _ => m.Groups[1].Value }));
                if (result.Length > MaxTextChars) return result.ToString();
            }
        }
        return result.Length == 0 ? "No text available in the supported PDF subset. Use Open externally for scanned, encoded, or complex PDFs." : result.ToString();
    }
}
