using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;

namespace Trex.Desktop.Pages;

/// <summary>Retained spatial model, immediate vector rendering. No layout physics, animation clock or per-edge controls.</summary>
public sealed class NexusCanvas : Control
{
    private NexusSnapshot _snapshot = new([], [], "");
    private Dictionary<string, NexusEntity> _entities = new(StringComparer.Ordinal);
    // Panning renders on every pointer move. Brushes, pens and label layouts depend only on the theme colour, the text and the
    // size, so they are kept between frames instead of being allocated for every node on every pass.
    private static readonly Dictionary<string, IBrush> BrushCache = new(StringComparer.Ordinal);
    private readonly Dictionary<(IBrush Brush, double Thickness, bool Dashed), Pen> _pens = [];
    private readonly Dictionary<(string Text, double Size, IBrush Brush), FormattedText> _labels = [];
    private const int MaximumCachedLabels = 4096;
    /// <summary>How many label layouts were created. Used by tests to show that a pan reuses them.</summary>
    internal int LabelLayoutsCreated { get; private set; }
    private IReadOnlyDictionary<string, Rect> _positions = new Dictionary<string, Rect>();
    private HashSet<string>? _visible;
    private HashSet<string> _neighbors = [];
    private Point? _pressed;
    private Vector _startPan;
    private string? _pressedId;
    public string Selected { get; private set; } = "";
    public double Zoom { get; private set; } = 1;
    public Vector Pan { get; private set; }
    public event Action<string>? Picked;
    public event Action? ViewChanged;
    public IReadOnlyDictionary<string, Rect> Positions => _positions;
    public NexusCanvas()
    {
        Focusable = true; ClipToBounds = true;
        AutomationProperties.SetName(this, "Nexus spatial atlas. Arrow keys explore entities; Enter inspects. Drag background to pan. Wheel zooms. Home fits.");
        Cursor = new Cursor(StandardCursorType.Hand);
        ActualThemeVariantChanged += (_, _) => { _labels.Clear(); _pens.Clear(); InvalidateVisual(); };
    }

    public void Set(NexusSnapshot snapshot, IReadOnlyDictionary<string, Rect> positions, HashSet<string>? visible)
    {
        _snapshot = snapshot; _positions = positions; _visible = visible;
        _entities = snapshot.Entities.DistinctBy(node => node.Id).ToDictionary(node => node.Id, StringComparer.Ordinal);
        _labels.Clear();
        Highlight(Selected);
    }
    public void Highlight(string id)
    {
        Selected = id;
        _neighbors = _snapshot.Relationships.Where(e => e.From == id || e.To == id).SelectMany(e => new[] { e.From, e.To }).Append(id).ToHashSet();
        InvalidateVisual();
    }
    private bool Visible(string id) => _visible is null || _visible.Contains(id);
    public Point Screen(Point point) => new(Bounds.Width / 2 + Pan.X + point.X * Zoom, Bounds.Height / 2 + Pan.Y + point.Y * Zoom);
    private Point Center(string id) { var box = _positions[id]; return new(box.Center.X, box.Top + 38); }
    public void Restore(double zoom, Vector pan) { AutoFit = false; Zoom = double.IsFinite(zoom) ? Math.Clamp(zoom, .12, 2.4) : 1; Pan = double.IsFinite(pan.X) && double.IsFinite(pan.Y) ? pan : default; InvalidateVisual(); }
    /// <summary>
    /// True while the framing is the canvas's own: the atlas fills whatever room it is given, so a panel that opens at one
    /// width and settles at another never leaves the nodes small in the middle with empty canvas above and below. A person
    /// who zooms or pans owns the framing until they ask to fit again.
    /// </summary>
    public bool AutoFit { get; private set; } = true;

    public void Fit()
    {
        var boxes = _positions.Where(p => Visible(p.Key)).Select(p => p.Value).ToArray();
        if (boxes.Length == 0 || Bounds.Width < 1 || Bounds.Height < 1) return;
        var union = boxes.Aggregate((a, b) => a.Union(b)).Inflate(60);
        Zoom = Math.Clamp(Math.Min(Bounds.Width / union.Width, Bounds.Height / union.Height), .12, 1.15);
        Pan = new Vector(-union.Center.X * Zoom, -union.Center.Y * Zoom);
        AutoFit = true;
        // Framing the atlas is not the person moving it: it is not a saved viewport, and it is not a change they made.
        InvalidateVisual();
    }
    public void Scale(double factor, Point? anchor = null)
    {
        var pivot = anchor ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var offset = pivot - new Point(Bounds.Width / 2, Bounds.Height / 2);
        AutoFit = false;
        var old = Zoom; Zoom = Math.Clamp(Zoom * factor, .12, 2.4);
        Pan = offset - (offset - Pan) * (Zoom / old); Changed();
    }
    private void Changed() { InvalidateVisual(); ViewChanged?.Invoke(); }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != BoundsProperty) return;
        InvalidateVisual();
        // The panel resizes after the atlas is first framed; follow it while the framing is still ours.
        if (AutoFit) Fit();
    }

    public override void Render(DrawingContext context)
    {
        using var perfTiming = PerfDiagnostics.Time("nexus.render");
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        var background = Brush(dark ? "#101923" : "#EEF3F7");
        var ink = Brush(dark ? "#E6EEF4" : "#163248");
        var muted = Brush(dark ? "#91A7BA" : "#516E82");
        context.FillRectangle(background, new Rect(Bounds.Size));
        var gridPen = PenFor(Brush(dark ? "#1C2A37" : "#DFE8EF"), 1);
        // Static surveying marks support spatial navigation without implying activity.
        for (var x = (Pan.X % 80 + 80) % 80; x < Bounds.Width; x += 80)
            for (var y = (Pan.Y % 80 + 80) % 80; y < Bounds.Height; y += 80)
            { context.DrawLine(gridPen, new(x - 2, y), new(x + 2, y)); context.DrawLine(gridPen, new(x, y - 2), new(x, y + 2)); }
        if (_snapshot.Entities.Count == 0)
        {
            Text(context, "Your workspace, connected.", new(28, 70), ink, 22);
            Text(context, "Recorded work and enabled project knowledge appear here.", new(28, 108), muted, 12);
            return;
        }
        using var clip = context.PushClip(new Rect(Bounds.Size));
        var entities = _entities;
        // How many recorded relationships each symbol has, so size can say "this is part of the work" instead of every symbol
        // claiming the same weight.
        var degree = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var relation in _snapshot.Relationships)
        {
            degree[relation.From] = degree.GetValueOrDefault(relation.From) + 1;
            degree[relation.To] = degree.GetValueOrDefault(relation.To) + 1;
        }
        foreach (var edge in _snapshot.Relationships)
        {
            if (!Visible(edge.From) || !Visible(edge.To) || !_positions.ContainsKey(edge.From) || !_positions.ContainsKey(edge.To)
                || !entities.TryGetValue(edge.From, out var source) || !entities.TryGetValue(edge.To, out var target)) continue;
            var chosen = edge.From == Selected || edge.To == Selected;
            if (Selected.Length > 0 && !chosen && Zoom < .55) continue;
            var from = Screen(Center(edge.From)); var to = Screen(Center(edge.To));
            if (ConnectionGeometry(from, to, GlyphRadius(source.Kind, Zoom, degree.GetValueOrDefault(edge.From)),
                GlyphRadius(target.Kind, Zoom, degree.GetValueOrDefault(edge.To))) is not { } curve) continue;
            var geometry = new StreamGeometry();
            using (var draw = geometry.Open()) { draw.BeginFigure(curve.Start, false); draw.CubicBezierTo(curve.Control1, curve.Control2, curve.End); draw.EndFigure(false); }
            var color = chosen ? Brush(dark ? "#8CE1DA" : "#137A80") : Brush(dark ? "#496378" : "#9AAEBE");
            using var opacity = context.PushOpacity(chosen ? .95 : Selected.Length > 0 ? .13 : edge.Kind == NexusRelationKind.Membership ? .25 : .5);
            var dashed = edge.Kind is NexusRelationKind.Provenance or NexusRelationKind.Reference;
            context.DrawGeometry(null, PenFor(color, chosen ? 2 : 1, dashed), geometry);
            if (chosen)
            {
                var pen = PenFor(color, 1.5);
                if (dashed) context.DrawLine(pen, curve.End - curve.Tangent * 4, curve.End);
                context.DrawLine(pen, curve.End, curve.Wing1);
                context.DrawLine(pen, curve.End, curve.Wing2);
            }
        }
        var viewport = new Rect(Bounds.Size).Inflate(120);
        foreach (var node in _snapshot.Entities)
        {
            if (!Visible(node.Id) || !_positions.ContainsKey(node.Id)) continue;
            var point = Screen(Center(node.Id)); if (!viewport.Contains(point)) continue;
            var chosen = node.Id == Selected;
            using var opacity = context.PushOpacity(Selected.Length == 0 || _neighbors.Contains(node.Id) ? 1 : .55);
            var accent = KindBrush(node.Kind, dark);
            var radius = GlyphRadius(node.Kind, Zoom, degree.GetValueOrDefault(node.Id));
            var fill = Brush(dark ? "#172735" : "#FFFFFF");
            if (chosen) context.DrawEllipse(null, PenFor(accent, 1.3), point, radius + 8, radius + 8);
            if (node.Active) context.DrawEllipse(null, PenFor(accent, 3), point, radius + 3, radius + 3);
            DrawGlyph(context, node.Kind, point, radius, fill, PenFor(accent, chosen ? 2.5 : 1.5));
            if (Zoom >= .55 || chosen)
            {
                var mark = node.Kind switch { NexusKind.Project => "N", NexusKind.Agent => Initials(node.Label), NexusKind.Task => "·", NexusKind.Tool => "+",
                    NexusKind.Memory => "≡", NexusKind.Skill => "*", NexusKind.Source => "‹›", _ => "" };
                CenterText(context, mark, point - new Vector(0, 9), accent, 15);
                var label = node.Label.Replace('\n', ' ').Replace('\r', ' ');
                var width = Math.Max(18, (int)(23 * Math.Min(Zoom, 1.4)));
                var split = label.Length > width ? label.LastIndexOf(' ', width) : -1;
                if (split < 1) split = width;
                var first = label.Length > width ? label[..split] : label;
                var rest = label.Length > width ? label[split..].TrimStart() : "";
                if (rest.Length > width) rest = rest[..Math.Max(1, width - 1)] + "…";
                CenterText(context, first, point + new Vector(0, radius + 10), ink, 12);
                if (rest.Length > 0) CenterText(context, rest, point + new Vector(0, radius + 25), ink, 12);
                if (Zoom >= .9 || chosen) CenterText(context, node.State.Length > 26 ? node.State[..25] + "…" : node.State,
                    point + new Vector(0, radius + (rest.Length > 0 ? 43 : 28)), node.Failed ? Brush(dark ? "#FFAB9E" : "#A62D28") : muted, 10);
                // What this agent or step used (skills, MCP servers, programs), so the map answers "with what" without opening the inspector.
                if (node.Uses.Length > 0 && (Zoom >= .9 || chosen))
                    CenterText(context, node.Uses.Length > 34 ? node.Uses[..33] + "…" : node.Uses,
                        point + new Vector(0, radius + (rest.Length > 0 ? 57 : 42)), KindBrush(NexusKind.Skill, dark), 10);
            }
            if (node.Failed) context.DrawEllipse(Brush("#E57468"), null, point + new Vector(radius, -radius), 4, 4);
        }

    }

    /// <summary>
    /// How big an entity is drawn. A symbol with no recorded relationship is a note on the map, not a place in it: drawn at
    /// seven tenths so the connected work leads the view. Every symbol used to be the same size, which let three records whose
    /// labels were state words ("Completed", "Request started") sit in the middle of an empty canvas looking like a legend and
    /// hiding the three real nodes at the bottom.
    /// </summary>
    private static double GlyphRadius(NexusKind kind, double zoom, int degree = 0) =>
        Math.Max(6, (kind == NexusKind.Project ? 33 : degree == 0 ? 16 : 23) * zoom);

    internal static (Point Start, Point Control1, Point Control2, Point End, Vector Tangent, Point Wing1, Point Wing2)?
        ConnectionGeometry(Point from, Point to, double sourceRadius, double targetRadius)
    {
        var delta = new Vector(to.X - from.X, to.Y - from.Y);
        var distance = delta.Length;
        const double gap = 2;
        if (distance <= sourceRadius + targetRadius + 2 * gap) return null;
        var direction = delta / distance;
        var normal = new Vector(-direction.Y, direction.X);
        var start = from + direction * (sourceRadius + gap);
        var end = to - direction * (targetRadius + gap);
        var span = new Vector(end.X - start.X, end.Y - start.Y);
        var bend = normal * Math.Min(40, span.Length * .16);
        var control1 = start + span * .32 + bend;
        var control2 = start + span * .68 + bend;
        var tail = new Vector(end.X - control2.X, end.Y - control2.Y);
        var tangent = tail / tail.Length;
        var wing = new Vector(-tangent.Y, tangent.X) * 3;
        var arrowBase = end - tangent * 7;
        return (start, control1, control2, end, tangent, arrowBase + wing, arrowBase - wing);
    }

    public static IBrush KindBrush(NexusKind kind, bool dark) => Brush((kind, dark) switch
    {
        (NexusKind.Agent, true) => "#88B8FF", (NexusKind.Agent, false) => "#386DB3",
        (NexusKind.Task, true) => "#80DFCA", (NexusKind.Task, false) => "#157F6D",
        (NexusKind.Artifact, true) => "#F2C884", (NexusKind.Artifact, false) => "#9B6519",
        (NexusKind.Memory, true) => "#C6ABF0", (NexusKind.Memory, false) => "#7950AD",
        (NexusKind.Source, true) => "#A3BCD0", (NexusKind.Source, false) => "#496D88",
        (NexusKind.Skill, true) => "#E3A5C0", (NexusKind.Skill, false) => "#A94C74",
        (_, true) => "#94DDE2", _ => "#227F88"
    });
    private static IBrush Brush(string hex)
    {
        lock (BrushCache)
        {
            if (!BrushCache.TryGetValue(hex, out var brush)) BrushCache[hex] = brush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(hex));
            return brush;
        }
    }
    private Pen PenFor(IBrush brush, double thickness, bool dashed = false)
    {
        if (!_pens.TryGetValue((brush, thickness, dashed), out var pen))
            _pens[(brush, thickness, dashed)] = pen = new Pen(brush, thickness, dashed ? DashStyle.Dash : null);
        return pen;
    }
    private FormattedText LabelLayout(string text, double size, IBrush brush)
    {
        if (_labels.TryGetValue((text, size, brush), out var formatted)) return formatted;
        if (_labels.Count >= MaximumCachedLabels) _labels.Clear();
        LabelLayoutsCreated++;
        return _labels[(text, size, brush)] = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Inter, Segoe UI"), size, brush);
    }
    private static string Initials(string label) => string.Concat(label.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => p[0])).ToUpperInvariant();
    private void Text(DrawingContext context, string text, Point point, IBrush brush, double size)
        => context.DrawText(LabelLayout(text, size, brush), point);
    private void CenterText(DrawingContext context, string text, Point point, IBrush brush, double size)
    {
        var formatted = LabelLayout(text, size, brush);
        context.DrawText(formatted, point - new Vector(formatted.Width / 2, 0));
    }
    private static void DrawGlyph(DrawingContext context, NexusKind kind, Point point, double radius, IBrush fill, Pen pen)
    {
        if (kind == NexusKind.Agent) { context.DrawEllipse(fill, pen, point, radius, radius); return; }
        if (kind == NexusKind.Memory)
        {
            context.DrawEllipse(fill, pen, point - new Vector(radius * .18, 0), radius * .85, radius);
            context.DrawEllipse(null, pen, point + new Vector(radius * .18, 0), radius * .85, radius); return;
        }
        var sides = kind == NexusKind.Task ? 4 : kind == NexusKind.Skill ? 3 : kind == NexusKind.Artifact ? 5 : 6;
        var geometry = new StreamGeometry();
        using (var draw = geometry.Open())
        {
            for (var i = 0; i < sides; i++)
            {
                var angle = -Math.PI / 2 + i * Math.PI * 2 / sides;
                var p = point + new Vector(Math.Cos(angle) * radius, Math.Sin(angle) * radius);
                if (i == 0) draw.BeginFigure(p, true); else draw.LineTo(p);
            }
            draw.EndFigure(true);
        }
        context.DrawGeometry(fill, pen, geometry);
        if (kind == NexusKind.Project) context.DrawEllipse(null, pen, point, radius * .7, radius * .7);
    }

    private string? Hit(Point point) => _snapshot.Entities.Reverse().Where(n => Visible(n.Id)).FirstOrDefault(n =>
    {
        var center = Screen(Center(n.Id));
        return new Rect(center.X - 82 * Zoom, center.Y - 35 * Zoom, 164 * Zoom, 115 * Zoom).Contains(point);
    })?.Id;
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var buttons = e.GetCurrentPoint(this).Properties;
        if (!buttons.IsLeftButtonPressed && !buttons.IsMiddleButtonPressed) return;
        Focus(); _pressed = e.GetPosition(this); _startPan = Pan; _pressedId = buttons.IsMiddleButtonPressed ? null : Hit(_pressed.Value); e.Pointer.Capture(this); e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pressed is not { } start || _pressedId is not null) return;
        var point = e.GetPosition(this);
        var delta = new Vector(point.X - start.X, point.Y - start.Y);
        if (delta.Length < 4 && Pan == _startPan) return;
        AutoFit = false;
        Pan = _startPan + delta;
        Changed();
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var point = e.GetPosition(this);
        if (_pressed is { } start && new Vector(point.X - start.X, point.Y - start.Y).Length < 4 && _pressedId is { } id) Picked?.Invoke(id);
        _pressed = null; _pressedId = null; e.Pointer.Capture(null);
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); _pressed = null; _pressedId = null; }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) { base.OnPointerWheelChanged(e); Scale(e.Delta.Y > 0 ? 1.13 : 1 / 1.13, e.GetPosition(this)); e.Handled = true; }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Home) Fit();
        else if (e.Key is Key.Add or Key.OemPlus) Scale(1.2);
        else if (e.Key is Key.Subtract or Key.OemMinus) Scale(1 / 1.2);
        else if (e.Key is Key.Right or Key.Down or Key.Left or Key.Up)
        {
            var nodes = _snapshot.Entities.Where(n => Visible(n.Id)).ToArray();
            if (nodes.Length == 0) return;
            var index = Array.FindIndex(nodes, n => n.Id == Selected);
            index = (index + (e.Key is Key.Left or Key.Up ? -1 : 1) + nodes.Length) % nodes.Length;
            Picked?.Invoke(nodes[index].Id);
        }
        else if (e.Key == Key.Enter && Selected.Length > 0) Picked?.Invoke(Selected);
        else return;
        e.Handled = true;
    }
}
