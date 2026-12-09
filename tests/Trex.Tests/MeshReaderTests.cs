using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Trex.Core.Attachments;

namespace Trex.Tests;

/// <summary>
/// The built-in mesh reader is the fallback for a machine with no web view. A compressed model used to reach the person as a
/// framework exception ("The given key was not present in the dictionary"); it now stops at the door with a sentence that says what
/// the file is and what would open it.
/// </summary>
public sealed class MeshReaderTests
{
    private static string Glb(string json, byte[] binary)
    {
        var path = Path.Combine(Path.GetTempPath(), "trex-mesh-" + Guid.NewGuid().ToString("N") + ".glb");
        var text = Encoding.UTF8.GetBytes(json);
        var padded = new byte[(text.Length + 3) / 4 * 4];
        text.CopyTo(padded, 0);
        for (var index = text.Length; index < padded.Length; index++) padded[index] = (byte)' ';
        var bin = new byte[(binary.Length + 3) / 4 * 4];
        binary.CopyTo(bin, 0);
        using var file = File.Create(path);
        using var writer = new BinaryWriter(file);
        writer.Write(0x46546C67u); writer.Write(2u); writer.Write((uint)(12 + 8 + padded.Length + 8 + bin.Length));
        writer.Write((uint)padded.Length); writer.Write(0x4E4F534Au); writer.Write(padded);
        writer.Write((uint)bin.Length); writer.Write(0x004E4942u); writer.Write(bin);
        return path;
    }

    [Fact]
    public void A_Draco_model_is_refused_in_words_rather_than_with_a_framework_exception()
    {
        var json = """
        {"asset":{"version":"2.0"},"extensionsRequired":["KHR_draco_mesh_compression"],
         "extensionsUsed":["KHR_draco_mesh_compression"],"scenes":[{"nodes":[0]}],"scene":0,"nodes":[{"mesh":0}],
         "meshes":[{"primitives":[{"attributes":{"POSITION":0},"mode":4,
           "extensions":{"KHR_draco_mesh_compression":{"bufferView":0,"attributes":{"POSITION":0}}}}]}],
         "buffers":[{"byteLength":4}],"bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":4}],
         "accessors":[{"componentType":5126,"count":3,"type":"VEC3"}]}
        """;
        var path = Glb(json, [0, 0, 0, 0]);
        try
        {
            var error = Assert.Throws<InvalidDataException>(() => StlMesh.ReadGltf(path, CancellationToken.None));
            Assert.Contains("compressed", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("dictionary", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("key", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void An_accessor_with_no_buffer_view_is_refused_the_same_way()
    {
        var json = """
        {"asset":{"version":"2.0"},"scenes":[{"nodes":[0]}],"scene":0,"nodes":[{"mesh":0}],
         "meshes":[{"primitives":[{"attributes":{"POSITION":0},"mode":4}]}],
         "buffers":[{"byteLength":4}],"bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":4}],
         "accessors":[{"componentType":5126,"count":3,"type":"VEC3"}]}
        """;
        var path = Glb(json, [0, 0, 0, 0]);
        try
        {
            var error = Assert.Throws<InvalidDataException>(() => StlMesh.ReadGltf(path, CancellationToken.None));
            Assert.Contains("compressed", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_plain_embedded_model_still_reads()
    {
        var positions = new byte[36];
        BinaryPrimitives.WriteSingleLittleEndian(positions.AsSpan(0), 0f);
        BinaryPrimitives.WriteSingleLittleEndian(positions.AsSpan(12), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(positions.AsSpan(24), 2f);
        var json = """
        {"asset":{"version":"2.0"},"scenes":[{"nodes":[0]}],"scene":0,"nodes":[{"mesh":0}],
         "meshes":[{"primitives":[{"attributes":{"POSITION":0},"mode":4}]}],
         "buffers":[{"byteLength":36}],"bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":36}],
         "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"}]}
        """;
        var path = Glb(json, positions);
        try
        {
            var mesh = StlMesh.ReadGltf(path, CancellationToken.None);
            Assert.Equal(1, mesh.TriangleCount);
        }
        finally { File.Delete(path); }
    }
}
