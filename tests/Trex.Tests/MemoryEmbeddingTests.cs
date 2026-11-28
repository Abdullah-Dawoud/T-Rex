using System.Security.Cryptography;
using System.Text.Json;
using Trex.Core.Memory;

namespace Trex.Tests;

public sealed class MemoryEmbeddingTests
{
    [Fact]
    public void Pooling_excludes_masked_padding_and_normalizes_output()
    {
        var vector = OnnxMemoryEmbedding.PoolAndNormalize([3, 4, 900, 900], [1, 0], 2);
        Assert.Equal(0.6f, vector[0], 5);
        Assert.Equal(0.8f, vector[1], 5);
    }

    [Theory]
    [InlineData(float.NaN, 1L)]
    [InlineData(float.PositiveInfinity, 1L)]
    [InlineData(0f, 1L)]
    [InlineData(1f, 0L)]
    [InlineData(1f, -1L)]
    [InlineData(1f, 2L)]
    public void Pooling_rejects_corrupt_outputs_or_masks(float value, long mask)
    {
        Assert.Throws<InvalidDataException>(() => OnnxMemoryEmbedding.PoolAndNormalize([value], [mask], 1));
    }

    [Fact]
    public void Bundle_rejects_duplicate_manifest_properties()
    {
        using var box = new Sandbox();
        WriteManifest(box.Root);
        var path = Path.Combine(box.Root, "embedding.json");
        var json = File.ReadAllText(path);
        File.WriteAllText(path, "{\"dimensions\":16," + json[1..]);
        var error = Assert.Throws<InvalidDataException>(() => new OnnxMemoryEmbedding(box.Root));
        Assert.Contains("Duplicate", error.Message);
    }

    [Fact]
    public void Missing_bundle_never_downloads_a_model()
    {
        using var box = new Sandbox();
        Assert.Throws<DirectoryNotFoundException>(() => new OnnxMemoryEmbedding(Path.Combine(box.Root, "absent")));
    }

    [Theory]
    [InlineData("../outside.onnx")]
    [InlineData("nested/model.onnx")]
    [InlineData("C:\\private\\model.onnx")]
    [InlineData("model.onnx:stream")]
    public void Bundle_rejects_nonlocal_artifact_names(string modelFile)
    {
        using var box = new Sandbox();
        WriteManifest(box.Root, modelFile: modelFile);
        Assert.Throws<InvalidDataException>(() => new OnnxMemoryEmbedding(box.Root));
    }

    [Theory]
    [InlineData(0, 128)]
    [InlineData(384, 1)]
    [InlineData(384, 513)]
    [InlineData(4097, 128)]
    public void Bundle_rejects_invalid_dimensions_or_token_limits(int dimensions, int tokenLimit)
    {
        using var box = new Sandbox();
        WriteManifest(box.Root, dimensions: dimensions, tokenLimit: tokenLimit);
        Assert.Throws<InvalidDataException>(() => new OnnxMemoryEmbedding(box.Root));
    }

    [Fact]
    public void Bundle_verifies_model_hash_before_native_loading()
    {
        using var box = new Sandbox();
        WriteManifest(box.Root);
        File.WriteAllBytes(Path.Combine(box.Root, "model.onnx"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(box.Root, "sentencepiece.bpe.model"), [4, 5, 6]);
        var error = Assert.Throws<InvalidDataException>(() => new OnnxMemoryEmbedding(box.Root));
        Assert.Contains("SHA256", error.Message);
    }

    [Fact]
    public void Bundle_verifies_tokenizer_hash_before_native_loading()
    {
        using var box = new Sandbox();
        byte[] model = [1, 2, 3];
        WriteManifest(box.Root, modelHash: Convert.ToHexString(SHA256.HashData(model)));
        File.WriteAllBytes(Path.Combine(box.Root, "model.onnx"), model);
        File.WriteAllBytes(Path.Combine(box.Root, "sentencepiece.bpe.model"), [4, 5, 6]);
        var error = Assert.Throws<InvalidDataException>(() => new OnnxMemoryEmbedding(box.Root));
        Assert.Contains("SHA256", error.Message);
    }

    private static void WriteManifest(string directory, string modelFile = "model.onnx", int dimensions = 384,
        int tokenLimit = 128, string? modelHash = null)
    {
        File.WriteAllText(Path.Combine(directory, "embedding.json"), JsonSerializer.Serialize(new
        {
            modelId = "intfloat/multilingual-e5-small", revision = "test-revision", dimensions, tokenLimit,
            queryPrefix = "query: ", documentPrefix = "passage: ", modelFile,
            tokenizerFile = "sentencepiece.bpe.model", modelSha256 = modelHash ?? new string('0', 64),
            tokenizerSha256 = new string('0', 64),
        }));
    }
}
