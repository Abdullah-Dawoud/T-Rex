using System.Text.Json;

namespace Trex.Core.Spino;

/// <summary>
/// Reads where Spino's hands went from a tool's answer: a drawing's <c>path</c>, a quick command's <c>trace</c>, or a click's <c>at</c>
/// (also inside a quick command's <c>steps</c>). The app moves Spino's own cursor along these points, so the person sees a second
/// pointer at work and their own stays theirs.
/// </summary>
public static class SpinoTrace
{
    /// <summary>The screen points, in order; empty when the answer says nothing about where Spino acted.</summary>
    public static IReadOnlyList<(int X, int Y)> Points(JsonElement result)
    {
        var points = new List<(int X, int Y)>();
        Collect(result, points, 0);
        return points;
    }

    /// <summary>Whether Spino had to borrow the person's own mouse for this (an app that ignores Spino's own input).</summary>
    public static bool UsedYourMouse(JsonElement result) =>
        result.ValueKind == JsonValueKind.Object && result.TryGetProperty("used_your_mouse", out var used) && used.ValueKind == JsonValueKind.True;

    private static void Collect(JsonElement element, List<(int X, int Y)> points, int depth)
    {
        if (depth > 3 || element.ValueKind != JsonValueKind.Object) return;
        foreach (var name in new[] { "path", "trace" })
            if (element.TryGetProperty(name, out var path) && path.ValueKind == JsonValueKind.Array)
                foreach (var point in path.EnumerateArray())
                    if (Point(point) is { } p) points.Add(p);
        if (element.TryGetProperty("at", out var at) && Point(at) is { } spot) points.Add(spot);
        if (element.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
            foreach (var step in steps.EnumerateArray()) Collect(step, points, depth + 1);
    }

    private static (int X, int Y)? Point(JsonElement point)
    {
        if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() < 2) return null;
        var x = point[0];
        var y = point[1];
        if (x.ValueKind != JsonValueKind.Number || y.ValueKind != JsonValueKind.Number) return null;
        return ((int)Math.Round(x.GetDouble()), (int)Math.Round(y.GetDouble()));
    }
}
