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
    private readonly Pen _edges = new(new SolidColorBrush(Color.FromRgb(78, 157, 222)), 1);
    private readonly Dictionary<uint, Pen> _materialPens = [];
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

    // Source material colors keep separate parts of a scene apart. Pens are cached per color.
    private Pen PenFor(uint argb)
    {
        if (_materialPens.TryGetValue(argb, out var pen)) return pen;
        var color = Color.FromRgb((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        return _materialPens[argb] = new Pen(new SolidColorBrush(color), 1);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var orientation = Matrix4x4.CreateFromYawPitchRoll(_yaw, _pitch, 0);
        var scale = Math.Min(Bounds.Width, Bounds.Height) * _zoom * .9;
        Point Project(Vector3 vertex)
        {
            var p = Vector3.Transform(new Vector3(vertex.X, vertex.Z, -vertex.Y), orientation);
            return new Point(Bounds.Width / 2 + p.X * scale, Bounds.Height / 2 - p.Y * scale) + _pan;
        }
        // Shaded solid: far triangles first. Studio lighting like a 3D application: a soft sky/ground ambient term, a key light, a fill light
        // from the other side, a rim light and a small specular highlight, so the shape reads as a body from every angle.
        var light = Vector3.Normalize(new Vector3(-.4f, .6f, .7f));
        var fill = Vector3.Normalize(new Vector3(.7f, .1f, .4f));
        var rim = Vector3.Normalize(new Vector3(0f, .3f, -1f));
        var viewDirection = Vector3.UnitZ;
        var faces = new List<(float Depth, Point A, Point B, Point C, float Lit, uint Color)>(_mesh.Preview.Count);
        foreach (var triangle in _mesh.Preview)
        {
            Vector3 View(Vector3 vertex) => Vector3.Transform(new Vector3(vertex.X, vertex.Z, -vertex.Y), orientation);
            var va = View(triangle.A); var vb = View(triangle.B); var vc = View(triangle.C);
            var normal = Vector3.Cross(vb - va, vc - va);
            normal = normal.LengthSquared() < 1e-12f ? Vector3.UnitZ : Vector3.Normalize(normal);
            // Face the normal toward the viewer so a mesh with flipped faces is lit the same as a correct one.
            if (Vector3.Dot(normal, viewDirection) < 0) normal = -normal;
            var sky = .5f + .5f * normal.Y; // brighter when the face points up on screen
            var key = Math.Max(Vector3.Dot(normal, light), 0);
            var side = Math.Max(Vector3.Dot(normal, fill), 0);
            var edge = Math.Max(Vector3.Dot(normal, rim), 0);
            var half = Vector3.Normalize(light + viewDirection);
            var specular = MathF.Pow(Math.Max(Vector3.Dot(normal, half), 0), 24) * .25f;
            var lit = Math.Clamp(.28f + .14f * sky + .62f * key + .22f * side + .12f * edge, 0, 1.15f);
            faces.Add(((va.Z + vb.Z + vc.Z) / 3, Project(triangle.A), Project(triangle.B), Project(triangle.C), lit + specular, triangle.Color));
        }
        faces.Sort((x, y) => x.Depth.CompareTo(y.Depth));
        var fillEdges = faces.Count <= 3000;
        foreach (var face in faces)
        {
            var baseColor = face.Color == 0 ? Color.FromRgb(120, 170, 220) : Color.FromRgb((byte)(face.Color >> 16), (byte)(face.Color >> 8), (byte)face.Color);
            byte Channel(byte value, float factor) => (byte)Math.Clamp(value * factor + (factor > 1 ? (factor - 1) * 255 : 0), 0, 255);
            var shaded = Color.FromRgb(Channel(baseColor.R, face.Lit), Channel(baseColor.G, face.Lit), Channel(baseColor.B, face.Lit));
            var geometry = new StreamGeometry();
            using (var g = geometry.Open()) { g.BeginFigure(face.A, true); g.LineTo(face.B); g.LineTo(face.C); g.EndFigure(true); }
            context.DrawGeometry(new SolidColorBrush(shaded), fillEdges ? new Pen(new SolidColorBrush(Color.FromArgb(70, 10, 20, 40)), .6) : null, geometry);
        }
    }
}
