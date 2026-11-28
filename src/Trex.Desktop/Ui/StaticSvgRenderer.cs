using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Trex.Core.Attachments;
using SkiaSharp;

namespace Trex.Desktop.Ui;

/// <summary>CPU rendering of a bounded static SVG subset. Unsupported features fail rather than disappear.</summary>
public static class StaticSvgRenderer
{
    public static byte[] Render(string source, CancellationToken token)
    {
        var doc = PreviewLimits.ValidateSvg(source);
        var root = doc.Root!;
        var width = (int)Number(root, "width"); var height = (int)Number(root, "height");
        if ((long)width * height * Math.Max(1, root.Descendants().Count()) > 128_000_000)
            throw new InvalidDataException("SVG exceeds the renderer's bounded pixel workload.");
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.Transparent);
        if (root.Attribute("viewBox") is { } view)
        {
            var box = Numbers(view.Value);
            if (box.Length != 4 || box[2] <= 0 || box[3] <= 0) throw new InvalidDataException("Invalid SVG viewBox.");
            var scale = Math.Min(width / box[2], height / box[3]);
            canvas.Translate((width - box[2] * scale) / 2, (height - box[3] * scale) / 2);
            canvas.Scale(scale); canvas.Translate(-box[0], -box[1]);
        }
        Draw(root, "black", "none", 1, 1, 0);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidDataException("PNG encoding failed.");
        return data.ToArray();

        void Draw(XElement element, string inheritedFill, string inheritedStroke, float inheritedWidth, float inheritedOpacity, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 32) throw new InvalidDataException("SVG nesting exceeds 32 levels.");
            if (element.Attributes().Any(attribute => attribute.Name.LocalName is "transform" or "style" or "clip-path" or "mask" or "filter" or "class"))
                throw new InvalidDataException("This renderer does not support transforms, CSS, clipping, masks or filters. Use flat SVG paths.");
            var fill = element.Attribute("fill")?.Value ?? inheritedFill;
            var stroke = element.Attribute("stroke")?.Value ?? inheritedStroke;
            var strokeWidth = Number(element, "stroke-width", inheritedWidth);
            var opacity = inheritedOpacity * Number(element, "opacity", 1);
            if (opacity < 0 || opacity > 1 || strokeWidth < 0) throw new InvalidDataException("Invalid SVG opacity or stroke width.");
            var name = element.Name.LocalName;
            if (name is "svg" or "g")
            {
                if (element.Attribute("fill-opacity") is not null || element.Attribute("stroke-opacity") is not null || opacity != 1)
                    throw new InvalidDataException("Group opacity is unsupported. Apply opacity to individual flat shapes.");
                foreach (var child in element.Elements()) Draw(child, fill, stroke, strokeWidth, opacity, depth + 1);
                return;
            }
            if (name is "title" or "desc") return;
            using var path = new SKPath();
            switch (name)
            {
                case "path":
                    using (var parsed = SKPath.ParseSvgPathData(element.Attribute("d")?.Value ?? "") ?? throw new InvalidDataException("Invalid SVG path data.")) path.AddPath(parsed);
                    break;
                case "rect":
                    var rect = SKRect.Create(Number(element, "x"), Number(element, "y"), Positive(element, "width"), Positive(element, "height"));
                    path.AddRoundRect(rect, Number(element, "rx"), Number(element, "ry", Number(element, "rx"))); break;
                case "circle": path.AddCircle(Number(element, "cx"), Number(element, "cy"), Positive(element, "r")); break;
                case "ellipse":
                    var rx = Positive(element, "rx"); var ry = Positive(element, "ry");
                    path.AddOval(SKRect.Create(Number(element, "cx") - rx, Number(element, "cy") - ry, 2 * rx, 2 * ry)); break;
                case "line": path.MoveTo(Number(element, "x1"), Number(element, "y1")); path.LineTo(Number(element, "x2"), Number(element, "y2")); fill = "none"; break;
                case "polygon": case "polyline":
                    var points = Numbers(element.Attribute("points")?.Value ?? "");
                    if (points.Length < 4 || points.Length % 2 != 0) throw new InvalidDataException("Invalid SVG points.");
                    path.MoveTo(points[0], points[1]); for (var index = 2; index < points.Length; index += 2) path.LineTo(points[index], points[index + 1]);
                    if (name == "polygon") path.Close(); break;
                default: throw new InvalidDataException("Unsupported static SVG element: " + name + ". Use outlined paths and flat colors.");
            }
            path.FillType = element.Attribute("fill-rule")?.Value == "evenodd" ? SKPathFillType.EvenOdd : SKPathFillType.Winding;
            Paint(fill, SKPaintStyle.Fill, Number(element, "fill-opacity", 1));
            Paint(stroke, SKPaintStyle.Stroke, Number(element, "stroke-opacity", 1));
            void Paint(string colorText, SKPaintStyle style, float componentOpacity)
            {
                if (colorText == "none") return;
                if (!SKColor.TryParse(colorText, out var color)) throw new InvalidDataException("Unsupported SVG color: " + colorText);
                if (componentOpacity < 0 || componentOpacity > 1) throw new InvalidDataException("Invalid SVG paint opacity.");
                using var paint = new SKPaint { Color = color.WithAlpha((byte)Math.Round(color.Alpha * opacity * componentOpacity)),
                    Style = style, StrokeWidth = strokeWidth, IsAntialias = true,
                    StrokeCap = element.Attribute("stroke-linecap")?.Value switch { "round" => SKStrokeCap.Round, "square" => SKStrokeCap.Square, _ => SKStrokeCap.Butt },
                    StrokeJoin = element.Attribute("stroke-linejoin")?.Value switch { "round" => SKStrokeJoin.Round, "bevel" => SKStrokeJoin.Bevel, _ => SKStrokeJoin.Miter } };
                canvas.DrawPath(path, paint);
            }
        }
    }

    private static float Positive(XElement element, string name) { var value = Number(element, name); return value >= 0 ? value : throw new InvalidDataException("Negative SVG dimension."); }
    private static float Number(XElement element, string name, float fallback = 0) => element.Attribute(name) is { } value ? Parse(value.Value) : fallback;
    private static float Parse(string value) => float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && float.IsFinite(result) && Math.Abs(result) <= 1_000_000 ? result : throw new InvalidDataException("SVG values must be finite unitless numbers.");
    private static float[] Numbers(string value) => Regex.Split(value.Trim(), @"[\s,]+", RegexOptions.None, TimeSpan.FromMilliseconds(100)).Select(Parse).ToArray();
}
