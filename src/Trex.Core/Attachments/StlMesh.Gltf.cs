using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;

namespace Trex.Core.Attachments;

public sealed partial record StlMesh
{
    private const int MaximumGltfBytes = 24 * 1024 * 1024;

    public static StlMesh ReadGltf(string path, CancellationToken token)
    {
        Memory.MemorySelectedFiles.DemandRegular(path);
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 or > MaximumGltfBytes) throw new InvalidDataException("glTF exceeds the preview size limit or is empty.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        ReadOnlyMemory<byte> json = bytes;
        ReadOnlyMemory<byte> binary = default;
        if (Path.GetExtension(path).Equals(".glb", StringComparison.OrdinalIgnoreCase))
        {
            if (bytes.Length < 20 || U32(bytes, 0) != 0x46546C67 || U32(bytes, 4) != 2 || U32(bytes, 8) != bytes.Length)
                throw new InvalidDataException("Invalid GLB 2.0 header.");
            var offset = 12;
            while (offset <= bytes.Length - 8)
            {
                var length = U32(bytes, offset);
                var type = U32(bytes, offset + 4);
                offset += 8;
                if (length > bytes.Length - offset) throw new InvalidDataException("Truncated GLB chunk.");
                var chunk = bytes.AsMemory(offset, (int)length);
                if (offset == 20 && type == 0x4E4F534A) json = chunk;
                else if (type == 0x004E4942) binary = chunk;
                offset += (int)length;
            }
            if (json.Length == bytes.Length || offset != bytes.Length) throw new InvalidDataException("Invalid GLB chunk layout.");
        }

        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 48 });
        var root = document.RootElement;
        var buffers = new List<ReadOnlyMemory<byte>>();
        long retainedBytes = 0;
        foreach (var buffer in root.GetProperty("buffers").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var size = buffer.GetProperty("byteLength").GetInt32();
            if (size < 0 || (retainedBytes += size) > MaximumGltfBytes) throw new InvalidDataException("glTF buffers exceed the preview limit.");
            ReadOnlyMemory<byte> data = binary;
            if (buffer.TryGetProperty("uri", out var address))
            {
                var uri = address.GetString() ?? "";
                const string embedded = "data:application/octet-stream;base64,";
                const string gltfEmbedded = "data:application/gltf-buffer;base64,";
                if (uri.StartsWith(embedded, StringComparison.Ordinal) || uri.StartsWith(gltfEmbedded, StringComparison.Ordinal))
                    data = Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);
                else throw new InvalidDataException("This preview supports embedded glTF buffers. Open external-buffer glTF in a native viewer.");
            }
            if (data.Length < size) throw new InvalidDataException("Truncated glTF buffer.");
            buffers.Add(data[..size]);
        }

        // A compressed or extension-dependent model is refused in words a person can act on, before any part of it is read. The full
        // 3D viewer opens both Draco and meshopt; this reader does not, and a framework message here would say nothing to anyone.
        if (root.TryGetProperty("extensionsRequired", out var required))
            foreach (var extension in required.EnumerateArray())
                if (extension.GetString() is "KHR_draco_mesh_compression" or "EXT_meshopt_compression")
                    throw new InvalidDataException("This model is compressed (Draco or meshopt). The built-in viewer cannot read it; the full 3D viewer can.");

        var triangles = new List<MeshTriangle>();
        var meshes = root.GetProperty("meshes");
        var visited = 0;
        if (root.TryGetProperty("nodes", out _) && root.TryGetProperty("scenes", out var scenes) && scenes.GetArrayLength() > 0)
        {
            var scene = scenes[OptionalInt(root, "scene")];
            if (scene.TryGetProperty("nodes", out var sceneNodes))
                foreach (var index in sceneNodes.EnumerateArray()) Walk(index.GetInt32(), Matrix4x4.Identity, 0);
        }
        else
            foreach (var mesh in meshes.EnumerateArray()) AddMesh(mesh, Matrix4x4.Identity);
        return Finish(triangles, yUp: true); // glTF is Y-up by specification

        void Walk(int index, Matrix4x4 parent, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 48 || ++visited > 20_000) throw new InvalidDataException("glTF node graph exceeds the preview limit.");
            var node = root.GetProperty("nodes")[index];
            var local = Matrix4x4.Identity;
            if (node.TryGetProperty("matrix", out var matrix))
            {
                var m = matrix.EnumerateArray().Select(value => value.GetSingle()).ToArray();
                if (m.Length != 16) throw new InvalidDataException("Invalid glTF node matrix.");
                local = new(m[0],m[1],m[2],m[3],m[4],m[5],m[6],m[7],m[8],m[9],m[10],m[11],m[12],m[13],m[14],m[15]);
            }
            else
            {
                if (node.TryGetProperty("scale", out var scale)) local *= Matrix4x4.CreateScale(Vector(scale));
                if (node.TryGetProperty("rotation", out var r)) local *= Matrix4x4.CreateFromQuaternion(new(r[0].GetSingle(), r[1].GetSingle(), r[2].GetSingle(), r[3].GetSingle()));
                if (node.TryGetProperty("translation", out var translation)) local *= Matrix4x4.CreateTranslation(Vector(translation));
            }
            var transform = local * parent;
            if (node.TryGetProperty("mesh", out var mesh)) AddMesh(meshes[mesh.GetInt32()], transform);
            if (node.TryGetProperty("children", out var children))
                foreach (var child in children.EnumerateArray()) Walk(child.GetInt32(), transform, depth + 1);
        }

        void AddMesh(JsonElement mesh, Matrix4x4 transform)
        {
            foreach (var primitive in mesh.GetProperty("primitives").EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (primitive.TryGetProperty("mode", out var mode) && mode.GetInt32() != 4) continue;
                var positions = Access(primitive.GetProperty("attributes").GetProperty("POSITION").GetInt32(), 12, 5126, "VEC3");
                var indexSize = 0;
                var indices = positions;
                if (primitive.TryGetProperty("indices", out var indexAccessor))
                {
                    var component = root.GetProperty("accessors")[indexAccessor.GetInt32()].GetProperty("componentType").GetInt32();
                    indexSize = component switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => throw new InvalidDataException("Unsupported glTF index type.") };
                    indices = Access(indexAccessor.GetInt32(), indexSize, component, "SCALAR");
                }
                if (indices.Count % 3 != 0 || triangles.Count + indices.Count / 3 > MaximumTriangles) throw new InvalidDataException("glTF exceeds the triangle limit or has incomplete triangles.");
                var color = PrimitiveColor(primitive);
                for (var i = 0; i < indices.Count; i += 3)
                {
                    token.ThrowIfCancellationRequested();
                    triangles.Add(new(Vertex(i), Vertex(i + 1), Vertex(i + 2), color));
                }
                Vector3 Vertex(int i)
                {
                    var index = indexSize == 0 ? (uint)i : indexSize switch
                    {
                        1 => indices.Data.Span[i * indices.Stride],
                        2 => BinaryPrimitives.ReadUInt16LittleEndian(indices.Data.Span[(i * indices.Stride)..]),
                        _ => U32(indices.Data.Span, i * indices.Stride),
                    };
                    if (index >= positions.Count) throw new InvalidDataException("glTF index is out of bounds.");
                    var data = positions.Data.Span[((int)index * positions.Stride)..];
                    var vector = Vector3.Transform(new Vector3(F32(data), F32(data[4..]), F32(data[8..])), transform);
                    if (!float.IsFinite(vector.LengthSquared()) || vector.LengthSquared() >= 1e30f)
                        throw new InvalidDataException("Invalid glTF coordinates.");
                    return vector;
                }
            }
        }

        // Base color of the primitive's material, as packed opaque ARGB. Missing or malformed material data means "no color".
        uint PrimitiveColor(JsonElement primitive)
        {
            try
            {
                if (!primitive.TryGetProperty("material", out var index) || !root.TryGetProperty("materials", out var materials)
                    || index.GetInt32() is var material && (material < 0 || material >= materials.GetArrayLength())) return 0;
                if (!materials[index.GetInt32()].TryGetProperty("pbrMetallicRoughness", out var pbr)
                    || !pbr.TryGetProperty("baseColorFactor", out var factor) || factor.GetArrayLength() < 3) return 0;
                static uint Channel(JsonElement value) => (uint)Math.Round(Math.Clamp(value.GetSingle(), 0f, 1f) * 255);
                return 0xFF000000u | Channel(factor[0]) << 16 | Channel(factor[1]) << 8 | Channel(factor[2]);
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException or KeyNotFoundException) { return 0; }
        }

        (ReadOnlyMemory<byte> Data, int Stride, int Count) Access(int index, int width, int component, string type)
        {
            var accessor = root.GetProperty("accessors")[index];
            if (accessor.TryGetProperty("sparse", out _) || accessor.GetProperty("componentType").GetInt32() != component || accessor.GetProperty("type").GetString() != type)
                throw new InvalidDataException("Unsupported glTF accessor.");
            if (!accessor.TryGetProperty("bufferView", out var viewIndex))
                throw new InvalidDataException("This model's geometry is compressed. The built-in viewer cannot read it; the full 3D viewer can.");
            var view = root.GetProperty("bufferViews")[viewIndex.GetInt32()];
            var buffer = buffers[view.GetProperty("buffer").GetInt32()];
            var offset = OptionalInt(view, "byteOffset");
            var length = view.GetProperty("byteLength").GetInt32();
            var start = OptionalInt(accessor, "byteOffset");
            var count = accessor.GetProperty("count").GetInt32();
            var stride = view.TryGetProperty("byteStride", out var strideValue) ? strideValue.GetInt32() : width;
            if (count <= 0 || stride < width || offset < 0 || length < 0 || offset + (long)length > buffer.Length
                || start < 0 || start + (long)(count - 1) * stride + width > length)
                throw new InvalidDataException("glTF accessor is out of bounds.");
            return (buffer.Slice(offset + start, length - start), stride, count);
        }
    }

    private static int OptionalInt(JsonElement element, string name) => element.TryGetProperty(name, out var value) ? value.GetInt32() : 0;
    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    private static float F32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadSingleLittleEndian(bytes);
    private static Vector3 Vector(JsonElement value) => new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
}
