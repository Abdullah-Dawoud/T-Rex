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
            else { _yaw += (float)delta.X * .012f; _pitch += (float)delta.Y * .012f; }
            InvalidateVisual();
        };
        PointerReleased += (_, e) => { _drag = null; e.Pointer.Capture(null); };
        PointerCaptureLost += (_, _) => _drag = null;
        PointerWheelChanged += (_, e) =>
        {
            _zoom = Math.Clamp(_zoom * (e.Delta.Y > 0 ? 1.15 : 1 / 1.15), .3, 6);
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
        // Shaded solid: far triangles first, each lit by one fixed light so the shape reads as a body, with its edges drawn over it.
        var light = Vector3.Normalize(new Vector3(-.4f, .6f, .7f));
        var faces = new List<(float Depth, Point A, Point B, Point C, float Lit, uint Color)>(_mesh.Preview.Count);
        foreach (var triangle in _mesh.Preview)
        {
            Vector3 View(Vector3 vertex) => Vector3.Transform(new Vector3(vertex.X, vertex.Z, -vertex.Y), orientation);
            var va = View(triangle.A); var vb = View(triangle.B); var vc = View(triangle.C);
            var normal = Vector3.Cross(vb - va, vc - va);
            normal = normal.LengthSquared() < 1e-12f ? Vector3.UnitZ : Vector3.Normalize(normal);
            var lit = Math.Abs(Vector3.Dot(normal, light)); // both sides lit: a mesh may have flipped faces
            faces.Add(((va.Z + vb.Z + vc.Z) / 3, Project(triangle.A), Project(triangle.B), Project(triangle.C), .25f + .75f * lit, triangle.Color));
        }
        faces.Sort((x, y) => x.Depth.CompareTo(y.Depth));
        var fillEdges = faces.Count <= 6000;
        foreach (var face in faces)
        {
            var baseColor = face.Color == 0 ? Color.FromRgb(120, 170, 220) : Color.FromRgb((byte)(face.Color >> 16), (byte)(face.Color >> 8), (byte)face.Color);
            var shaded = Color.FromRgb((byte)(baseColor.R * face.Lit), (byte)(baseColor.G * face.Lit), (byte)(baseColor.B * face.Lit));
            var geometry = new StreamGeometry();
            using (var g = geometry.Open()) { g.BeginFigure(face.A, true); g.LineTo(face.B); g.LineTo(face.C); g.EndFigure(true); }
            context.DrawGeometry(new SolidColorBrush(shaded), fillEdges ? new Pen(new SolidColorBrush(Color.FromArgb(70, 10, 20, 40)), .6) : null, geometry);
        }
    }
}
