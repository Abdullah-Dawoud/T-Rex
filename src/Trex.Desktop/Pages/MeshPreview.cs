using System.Numerics;
using Trex.Core.Attachments;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Trex.Desktop.Pages;

internal sealed class MeshPreview : Control
{
    private const float InitialYaw = -.45f;
    private const float InitialPitch = .55f;
    private readonly StlMesh _mesh;
    private Vector3[][]? _normals;
    private Point? _drag;
    private float _yaw = InitialYaw;
    private float _pitch = InitialPitch;
    private double _zoom = 1;
    private Avalonia.Vector _pan;
    private bool _panning;

    public MeshPreview(StlMesh mesh)
    {
        _mesh = mesh;
        MinHeight = 280;
        ClipToBounds = true;
        Avalonia.Automation.AutomationProperties.SetName(this, "3D viewer. Drag to orbit. Middle drag to pan. Wheel to zoom.");
        PointerPressed += (_, e) =>
        {
            var buttons = e.GetCurrentPoint(this).Properties;
            if (!buttons.IsLeftButtonPressed && !buttons.IsMiddleButtonPressed) return;
            _panning = buttons.IsMiddleButtonPressed;
            _drag = e.GetPosition(this);
            e.Pointer.Capture(this);
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (_drag is not { } start) return;
            var now = e.GetPosition(this);
            var delta = now - start;
            _drag = now;
            if (_panning) _pan += delta;
            else { _yaw += (float)delta.X * .012f; _pitch = Math.Clamp(_pitch + (float)delta.Y * .012f, -1.55f, 1.55f); }
            InvalidateVisual();
        };
        PointerReleased += (_, e) => { _drag = null; e.Pointer.Capture(null); };
        DoubleTapped += (_, _) => ResetView();
        PointerCaptureLost += (_, _) => _drag = null;
        PointerWheelChanged += (_, e) =>
        {
            _zoom = Math.Clamp(_zoom * (e.Delta.Y > 0 ? 1.15 : 1 / 1.15), .15, 20);
            InvalidateVisual();
            e.Handled = true;
        };
    }

    public void ResetView()
    {
        _yaw = InitialYaw;
        _pitch = InitialPitch;
        _zoom = 1;
        _pan = default;
        InvalidateVisual();
    }

    /// <summary>
    /// Smooth normals: a corner takes the area-weighted average of the faces that meet there within about 40 degrees, so curved
    /// parts shade smoothly and sharp edges stay sharp.
    /// </summary>
    internal static Vector3[][] SmoothNormals(IReadOnlyList<MeshTriangle> triangles)
    {
        var raw = new Vector3[triangles.Count];
        var unit = new Vector3[triangles.Count];
        var at = new Dictionary<(long, long, long), List<int>>();
        static (long, long, long) Key(Vector3 v) => WeldKey(v);
        for (var i = 0; i < triangles.Count; i++)
        {
            var t = triangles[i];
            raw[i] = Vector3.Cross(t.B - t.A, t.C - t.A);
            unit[i] = raw[i].LengthSquared() < 1e-14f ? Vector3.UnitZ : Vector3.Normalize(raw[i]);
            foreach (var corner in new[] { t.A, t.B, t.C })
            {
                var key = Key(corner);
                if (!at.TryGetValue(key, out var list)) at[key] = list = [];
                list.Add(i);
            }
        }
        var result = new Vector3[triangles.Count][];
        for (var i = 0; i < triangles.Count; i++)
        {
            var t = triangles[i];
            var corners = new[] { t.A, t.B, t.C };
            var normals = new Vector3[3];
            for (var k = 0; k < 3; k++)
            {
                var sum = Vector3.Zero;
                foreach (var j in at[Key(corners[k])])
                    if (Vector3.Dot(unit[i], unit[j]) >= .75f) sum += raw[j];
                normals[k] = sum.LengthSquared() < 1e-14f ? unit[i] : Vector3.Normalize(sum);
            }
            result[i] = normals;
        }
        return result;
    }

    /// <summary>
    /// The key that welds corners closer than 1/5000 of a unit. The product is taken in
    /// double and stored in a long: in float it stops being exact past about 3350 units,
    /// and in an int it overflows past about 430,000, so on a mesh in millimetres or at
    /// world scale unrelated corners would share a key.
    /// </summary>
    internal static (long, long, long) WeldKey(Vector3 v) =>
        ((long)Math.Round(v.X * 5000d), (long)Math.Round(v.Y * 5000d), (long)Math.Round(v.Z * 5000d));

    private static readonly Vector3 KeyLight = Vector3.Normalize(new Vector3(-.4f, .6f, .7f));
    private static readonly Vector3 FillLight = Vector3.Normalize(new Vector3(.7f, .1f, .4f));
    private static readonly Vector3 RimLight = Vector3.Normalize(new Vector3(0f, .3f, -1f));

    /// <summary>
    /// Studio shading for one surface point: a sky and ground hemisphere for the ambient light, a key, a fill and a rim light, and a
    /// reflection of a studio environment (sky, ground and a soft box) that grows toward grazing angles (Fresnel). The normal faces
    /// the viewer, who looks along -Z. Colors are 0..1.
    /// </summary>
    private static Vector3 Shade(Vector3 normal, Vector3 albedo)
    {
        var up = .5f + .5f * normal.Y;
        var ambient = Vector3.Lerp(new Vector3(.20f, .18f, .17f), new Vector3(.60f, .68f, .80f), up);
        var key = Math.Max(Vector3.Dot(normal, KeyLight), 0);
        var side = Math.Max(Vector3.Dot(normal, FillLight), 0);
        var edge = Math.Max(Vector3.Dot(normal, RimLight), 0);
        var diffuse = albedo * (ambient * .85f + new Vector3(1f, .96f, .90f) * key * .78f + new Vector3(.75f, .85f, 1f) * side * .26f + new Vector3(.9f, .95f, 1f) * edge * .12f);
        var reflected = Vector3.Reflect(new Vector3(0, 0, -1), normal);
        var environment = Vector3.Lerp(new Vector3(.14f, .13f, .13f), new Vector3(.78f, .86f, .98f), .5f + .5f * reflected.Y);
        var softBox = MathF.Pow(Math.Max(Vector3.Dot(reflected, KeyLight), 0), 14) * .55f;
        var fresnel = .04f + .96f * MathF.Pow(1 - Math.Clamp(normal.Z, 0, 1), 5);
        var color = diffuse * (1 - fresnel * .5f) + environment * (fresnel * .6f + .05f) + new Vector3(softBox);
        return Vector3.Clamp(color, Vector3.Zero, Vector3.One);
    }

    private static Color ToColor(Vector3 value) => Color.FromRgb((byte)(value.X * 255), (byte)(value.Y * 255), (byte)(value.Z * 255));

    private static float Luma(Vector3 value) => .2126f * value.X + .7152f * value.Y + .0722f * value.Z;

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        _normals ??= SmoothNormals(_mesh.Preview);
        var orientation = Matrix4x4.CreateFromYawPitchRoll(_yaw, _pitch, 0);
        var scale = Math.Min(Bounds.Width, Bounds.Height) * _zoom * .9;
        Vector3 ToView(Vector3 vertex) => Vector3.Transform(new Vector3(vertex.X, vertex.Z, -vertex.Y), orientation);
        Point Project(Vector3 view) => new Point(Bounds.Width / 2 + view.X * scale, Bounds.Height / 2 - view.Y * scale) + _pan;
        var faces = new List<(float Depth, Point[] P, Vector3[] Color, Vector3 Flat)>(_mesh.Preview.Count);
        for (var index = 0; index < _mesh.Preview.Count; index++)
        {
            var triangle = _mesh.Preview[index];
            var views = new[] { ToView(triangle.A), ToView(triangle.B), ToView(triangle.C) };
            var faceNormal = Vector3.Cross(views[1] - views[0], views[2] - views[0]);
            // Face the normal toward the viewer so a mesh with flipped faces is lit the same as a correct one.
            var flip = faceNormal.LengthSquared() > 1e-12f && Vector3.Dot(faceNormal, Vector3.UnitZ) < 0 ? -1f : 1f;
            var albedoColor = triangle.Color == 0 ? Color.FromRgb(168, 178, 192) : Color.FromRgb((byte)(triangle.Color >> 16), (byte)(triangle.Color >> 8), (byte)triangle.Color);
            var albedo = new Vector3(albedoColor.R, albedoColor.G, albedoColor.B) / 255f;
            var colors = new Vector3[3];
            for (var k = 0; k < 3; k++)
            {
                var source = _normals[index][k];
                var normal = Vector3.TransformNormal(new Vector3(source.X, source.Z, -source.Y), orientation) * flip;
                colors[k] = Shade(Vector3.Normalize(normal), albedo);
            }
            faces.Add(((views[0].Z + views[1].Z + views[2].Z) / 3, [Project(views[0]), Project(views[1]), Project(views[2])], colors, (colors[0] + colors[1] + colors[2]) / 3));
        }
        faces.Sort((x, y) => x.Depth.CompareTo(y.Depth));
        // A model with few faces gets a gradient across each face (smooth shading). A dense model gets one blended color per face,
        // which already looks smooth at that size.
        var gradients = faces.Count <= 4000;
        foreach (var face in faces)
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open()) { g.BeginFigure(face.P[0], true); g.LineTo(face.P[1]); g.LineTo(face.P[2]); g.EndFigure(true); }
            IBrush brush = new SolidColorBrush(ToColor(face.Flat));
            if (gradients && Gradient(face.P, face.Color) is { } shaded) brush = shaded;
            // A hairline in the face color closes the seams between neighbouring faces.
            context.DrawGeometry(brush, new Pen(new SolidColorBrush(ToColor(face.Flat)), .7), geometry);
        }
    }

    /// <summary>The color across a triangle is linear, so one gradient along its brightness axis reproduces the shading of the three corners.</summary>
    private static LinearGradientBrush? Gradient(Point[] p, Vector3[] c)
    {
        var l = new[] { Luma(c[0]), Luma(c[1]), Luma(c[2]) };
        var d1 = p[1] - p[0];
        var d2 = p[2] - p[0];
        var det = d1.X * d2.Y - d1.Y * d2.X;
        if (Math.Abs(det) < 1e-6) return null;
        var dl1 = l[1] - l[0];
        var dl2 = l[2] - l[0];
        var gx = (dl1 * d2.Y - dl2 * d1.Y) / det;
        var gy = (dl2 * d1.X - dl1 * d2.X) / det;
        var length = Math.Sqrt(gx * gx + gy * gy);
        if (length < 1e-5) return null;
        var direction = new Avalonia.Vector(gx / length, gy / length);
        var along = p.Select(point => (point.X - p[0].X) * direction.X + (point.Y - p[0].Y) * direction.Y).ToArray();
        var start = p[0] + direction * along.Min();
        var end = p[0] + direction * along.Max();
        Color At(Point point)
        {
            var q = point - p[0];
            var b1 = (q.X * d2.Y - q.Y * d2.X) / det;
            var b2 = (d1.X * q.Y - d1.Y * q.X) / det;
            return ToColor(Vector3.Clamp(c[0] + (c[1] - c[0]) * (float)b1 + (c[2] - c[0]) * (float)b2, Vector3.Zero, Vector3.One));
        }
        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(start, RelativeUnit.Absolute),
            EndPoint = new RelativePoint(end, RelativeUnit.Absolute),
            GradientStops = [new GradientStop(At(start), 0), new GradientStop(At(end), 1)],
        };
    }
}
