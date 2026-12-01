using System.Globalization;
using System.Numerics;

namespace Trex.Core.Attachments;

/// <summary>Color is packed ARGB from the source material when the format has one (glTF base color); 0 means "no color".</summary>
public readonly record struct MeshTriangle(Vector3 A, Vector3 B, Vector3 C, uint Color = 0);

public sealed partial record StlMesh(IReadOnlyList<MeshTriangle> Preview, int TriangleCount)
{
    private const int MaximumTriangles = 200_000;
    private const int PreviewTriangles = 20000;

    public static StlMesh Read(string path, CancellationToken token)
    {
        Memory.MemorySelectedFiles.DemandRegular(path);
        using var input = File.OpenRead(path);
        if (input.Length is < 15 or > 24 * 1024 * 1024) throw new InvalidDataException("STL exceeds the preview size limit or is empty.");
        using var binary = new BinaryReader(input, System.Text.Encoding.UTF8, leaveOpen: true);
        var triangles = new List<MeshTriangle>();
        if (input.Length >= 84)
        {
            input.Position = 80;
            var count = binary.ReadUInt32();
            if (84 + count * 50L == input.Length)
            {
                if (count > MaximumTriangles) throw new InvalidDataException("STL exceeds the preview triangle limit.");
                for (var i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    input.Position += 12;
                    Vector3 Vertex() => new(binary.ReadSingle(), binary.ReadSingle(), binary.ReadSingle());
                    Add(new(Vertex(), Vertex(), Vertex()));
                    binary.ReadUInt16();
                }
                return Finish(triangles);
            }
        }
        input.Position = 0;
        using var reader = new StreamReader(input);
        if (reader.ReadLine()?.TrimStart().StartsWith("solid", StringComparison.OrdinalIgnoreCase) != true)
            throw new InvalidDataException("Invalid STL header.");
        var vertices = new List<Vector3>(3);
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            var value = line.AsSpan().Trim();
            if (!value.StartsWith("vertex ", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("vertex\t", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = value.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 4 || !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                || !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                throw new InvalidDataException("Invalid STL vertex.");
            vertices.Add(new(x, y, z));
            if (vertices.Count != 3) continue;
            Add(new(vertices[0], vertices[1], vertices[2]));
            vertices.Clear();
        }
        if (vertices.Count > 0) throw new InvalidDataException("STL ends in an incomplete triangle.");
        return Finish(triangles);

        void Add(MeshTriangle triangle)
        {
            if (triangles.Count >= MaximumTriangles) throw new InvalidDataException("STL exceeds the preview triangle limit.");
            static bool Valid(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z)
                && Vector3.Abs(v).LengthSquared() < 1e30f;
            if (!Valid(triangle.A) || !Valid(triangle.B) || !Valid(triangle.C)) throw new InvalidDataException("Invalid STL coordinates.");
            triangles.Add(triangle);
        }

    }

    public static StlMesh ReadObj(string path, CancellationToken token)
    {
        Memory.MemorySelectedFiles.DemandRegular(path);
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 or > 16 * 1024 * 1024) throw new InvalidDataException("OBJ exceeds the preview size limit or is empty.");
        using var reader = new StreamReader(stream);
        var vertices = new List<Vector3>();
        var triangles = new List<MeshTriangle>();
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            var comment = line.IndexOf('#');
            if (comment >= 0) line = line[..comment];
            var value = line.AsSpan().Trim();
            if (value.Length < 2 || !char.IsWhiteSpace(value[1]) || value[0] is not ('v' or 'f')) continue;
            if (value.Length > 16_384) throw new InvalidDataException("OBJ record exceeds the preview limit.");
            var fields = value.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (value[0] == 'v')
            {
                if (vertices.Count >= MaximumTriangles || fields.Length < 4
                    || !Coordinate(fields[1], out var x) || !Coordinate(fields[2], out var y) || !Coordinate(fields[3], out var z))
                    throw new InvalidDataException("Invalid OBJ vertex or vertex limit exceeded.");
                vertices.Add(new(x, y, z));
                continue;
            }
            if (fields.Length < 4 || triangles.Count + fields.Length - 3 > MaximumTriangles)
                throw new InvalidDataException("Invalid OBJ face or triangle limit exceeded.");
            var first = Vertex(fields[1]);
            var previous = Vertex(fields[2]);
            foreach (var field in fields.Skip(3))
            {
                var next = Vertex(field);
                triangles.Add(new(first, previous, next));
                previous = next;
            }
        }
        return Finish(triangles, yUp: true); // OBJ files from Blender, Maya and most tools are Y-up

        Vector3 Vertex(string field)
        {
            var separator = field.IndexOf('/');
            if (!int.TryParse(separator < 0 ? field.AsSpan() : field.AsSpan(0, separator), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var index) || index == 0)
                throw new InvalidDataException("Invalid OBJ vertex reference.");
            var offset = index < 0 ? vertices.Count + index : index - 1;
            if ((uint)offset >= (uint)vertices.Count) throw new InvalidDataException("OBJ vertex reference is out of bounds.");
            return vertices[offset];
        }

        static bool Coordinate(string field, out float value) =>
            float.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value) && Math.Abs(value) < 1e14f;
    }

    /// <param name="yUp">The source format is Y-up (glTF, OBJ). The viewer is Z-up like STL, so the model is turned upright instead of lying on its side.</param>
    private static StlMesh Finish(List<MeshTriangle> triangles, bool yUp = false)
        {
            if (triangles.Count == 0) throw new InvalidDataException("Mesh has no triangles.");
            if (yUp)
            {
                static Vector3 Upright(Vector3 v) => new(v.X, -v.Z, v.Y);
                for (var index = 0; index < triangles.Count; index++)
                {
                    var t = triangles[index];
                    triangles[index] = new MeshTriangle(Upright(t.A), Upright(t.B), Upright(t.C), t.Color);
                }
            }
            var min = triangles.Aggregate(triangles[0].A, (a, t) => Vector3.Min(a, Vector3.Min(t.A, Vector3.Min(t.B, t.C))));
            var max = triangles.Aggregate(triangles[0].A, (a, t) => Vector3.Max(a, Vector3.Max(t.A, Vector3.Max(t.B, t.C))));
            var center = (max + min) / 2;
            var scale = Math.Max((max - min).Length(), 1e-10f);
            var stride = (triangles.Count + PreviewTriangles - 1) / PreviewTriangles;
            return new(triangles.Where((_, index) => index % stride == 0)
                .Select(t => new MeshTriangle((t.A - center) / scale, (t.B - center) / scale, (t.C - center) / scale, t.Color)).ToArray(), triangles.Count);
        }
}
