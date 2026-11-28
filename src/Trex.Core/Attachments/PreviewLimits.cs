using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Trex.Core.Attachments;

/// <summary>Bounds and safe-SVG validation shared by the artifact previews. Not tied to any generator.</summary>
public static class PreviewLimits
{
    public const int MaxSvgCharacters = 120_000;
    public const int MaxDimension = 2048;
    public const long MaxVideoBytes = 512L * 1024 * 1024;

    public static XDocument ValidateSvg(string source)
    {
        if (source.Length > MaxSvgCharacters) throw new InvalidDataException("SVG exceeds the 120,000 character limit.");
        using var reader = XmlReader.Create(new StringReader(source), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxSvgCharacters });
        var doc = XDocument.Load(reader);
        if (doc.DescendantNodes().OfType<XProcessingInstruction>().Any()) throw new InvalidDataException("SVG processing instructions are unsupported.");
        if (doc.Root?.Name.LocalName != "svg") throw new InvalidDataException("Invalid SVG root.");
        foreach (var dimension in new[] { "width", "height" })
            if (!double.TryParse((string?)doc.Root.Attribute(dimension), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number) || number < 1 || number > MaxDimension || number != Math.Truncate(number))
                throw new InvalidDataException("SVG requires integer width and height between 1 and 2048 before rendering.");
        var elements = doc.Descendants().ToArray();
        if (elements.Length > 512) throw new InvalidDataException("SVG element limit exceeded.");
        var tags = new HashSet<string>(["svg", "g", "rect", "circle", "ellipse", "line", "polygon", "polyline", "path", "text", "title", "desc"], StringComparer.Ordinal);
        var attributes = new HashSet<string>(["width", "height", "viewBox", "x", "y", "x1", "x2", "y1", "y2", "cx", "cy", "r", "rx", "ry", "points", "d", "fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "fill-rule", "opacity", "fill-opacity", "stroke-opacity", "transform", "font-size", "font-family", "font-weight", "text-anchor", "dominant-baseline", "id", "version"], StringComparer.Ordinal);
        foreach (var element in elements)
        {
            if (!tags.Contains(element.Name.LocalName) || element.Name.NamespaceName is not ("" or "http://www.w3.org/2000/svg") || element.Ancestors().Count() > 24)
                throw new InvalidDataException("Unsupported or unsafe SVG element.");
            foreach (var a in element.Attributes())
            {
                if (a.IsNamespaceDeclaration) { if (a.Value != "http://www.w3.org/2000/svg") throw new InvalidDataException("Unsupported SVG namespace."); continue; }
                if (a.Name.NamespaceName.Length > 0 || !attributes.Contains(a.Name.LocalName) || a.Value.Length > 20000 || a.Value.Contains("url", StringComparison.OrdinalIgnoreCase) || a.Value.Contains('\\'))
                    throw new InvalidDataException("Unsupported or unsafe SVG attribute or reference.");
            }
        }
        return doc;
    }
}
