using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace Trex.Core.Memory;

public sealed record EmbeddingProfile(string ModelId, string Revision, int Dimensions, string Fingerprint);

public interface ILocalEmbeddingProvider
{
    EmbeddingProfile Profile { get; }
    Task<float[]> EmbedAsync(string text, bool query, CancellationToken token = default);
}

/// <summary>
/// Optional CPU inference from an explicitly configured, hash-verified local bundle.
/// Loading and inference errors are deliberately returned to the caller, which owns lexical fallback.
/// This provider never fetches files, registers custom native operators, or writes configuration.
/// </summary>
public sealed class OnnxMemoryEmbedding : ILocalEmbeddingProvider, IAsyncDisposable
{
    private const long MaximumModelBytes = 768L * 1024 * 1024;
    private readonly InferenceSession _session;
    private readonly SentencePieceTokenizer _tokenizer;
    private readonly BundleManifest _manifest;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _pending;
    private volatile bool _disposed;

    public EmbeddingProfile Profile { get; }

    public OnnxMemoryEmbedding(string bundleDirectory)
    {
        var directory = Path.GetFullPath(bundleDirectory);
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("Embedding bundle directory does not exist.");
        RejectLinks(directory);
        var manifestBytes = ReadArtifact(directory, "embedding.json", 32 * 1024);
        using (var document = JsonDocument.Parse(manifestBytes))
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Embedding manifest must be a JSON object.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
                if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate embedding manifest property.");
        }
        _manifest = JsonSerializer.Deserialize<BundleManifest>(manifestBytes, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        }) ?? throw new InvalidDataException("Missing embedding manifest.");
        ValidateManifest(_manifest);
        var model = ReadArtifact(directory, _manifest.ModelFile, MaximumModelBytes);
        VerifyHash(model, _manifest.ModelSha256);
        var tokenizerBytes = ReadArtifact(directory, _manifest.TokenizerFile, 16 * 1024 * 1024);
        VerifyHash(tokenizerBytes, _manifest.TokenizerSha256);
        using var tokenizerStream = new MemoryStream(tokenizerBytes, writable: false);
        _tokenizer = SentencePieceTokenizer.Create(tokenizerStream, addBeginningOfSentence: false, addEndOfSentence: false);
        if (_tokenizer.UnknownId != 0 || _tokenizer.BeginningOfSentenceId != 1 || _tokenizer.EndOfSentenceId != 2)
            throw new InvalidDataException("The bundle requires the verified XLM-R SentencePiece vocabulary layout.");
        using var options = new SessionOptions
        {
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
        };
        // Loading bytes prevents an ONNX external-data reference from reading an adjacent/private file.
        _session = new InferenceSession(model, options);
        try
        {
            ValidateModel();
            var fingerprint = Convert.ToHexString(SHA256.HashData(
                manifestBytes.Concat(Encoding.UTF8.GetBytes(EarlierNames.EmbeddingRecipe)).ToArray())).ToLowerInvariant();
            Profile = new(_manifest.ModelId, _manifest.Revision, _manifest.Dimensions, fingerprint);
        }
        catch { _session.Dispose(); throw; }
    }

    public async Task<float[]> EmbedAsync(string text, bool query, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        if (text.Length > 32_768) throw new ArgumentOutOfRangeException(nameof(text), "Embedding input exceeds 32768 characters.");
        if (Interlocked.Increment(ref _pending) > 8)
        {
            Interlocked.Decrement(ref _pending);
            throw new InvalidOperationException("Local embedding queue is full.");
        }
        try
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return await Task.Run(() => Infer(text, query, token), token).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }
        finally { Interlocked.Decrement(ref _pending); }
    }

    private float[] Infer(string text, bool query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ids = Tokenize(text, query);
        var mask = Enumerable.Repeat(1L, ids.Length).ToArray();
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids, [1, ids.Length])),
            NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(mask, [1, ids.Length])),
        };
        if (_session.InputMetadata.ContainsKey("token_type_ids"))
            inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(new long[ids.Length], [1, ids.Length])));
        using var run = new RunOptions();
        using var cancellation = token.Register(() => run.Terminate = true);
        try
        {
            using var results = _session.Run(inputs, ["last_hidden_state"], run);
            token.ThrowIfCancellationRequested();
            var output = results.Single().AsTensor<float>();
            if (output.Rank != 3 || output.Dimensions[0] != 1 || output.Dimensions[1] != ids.Length || output.Dimensions[2] != Profile.Dimensions)
                throw new InvalidDataException("Unexpected embedding tensor dimensions.");
            return PoolAndNormalize(output.ToArray(), mask, Profile.Dimensions);
        }
        catch (OnnxRuntimeException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
    }

    internal long[] Tokenize(string text, bool query)
    {
        // Hugging Face XLMRobertaTokenizer maps ordinary SentencePiece IDs by +1, unknown 0 to 3,
        // and adds CLS=0 / SEP=2. Do not lowercase or apply Arabic/identifier normalization here.
        var pieces = _tokenizer.EncodeToIds((query ? _manifest.QueryPrefix : _manifest.DocumentPrefix) + text,
            false, false, _manifest.TokenLimit - 2, out _, out _);
        var ids = new long[pieces.Count + 2];
        ids[0] = 0;
        for (var i = 0; i < pieces.Count; i++) ids[i + 1] = pieces[i] == 0 ? 3 : pieces[i] + 1L;
        ids[^1] = 2;
        return ids;
    }

    internal static float[] PoolAndNormalize(float[] hidden, long[] mask, int dimensions)
    {
        if (dimensions < 1 || hidden.Length != checked(mask.Length * dimensions))
            throw new InvalidDataException("Invalid embedding tensor.");
        var pooled = new double[dimensions];
        var count = 0;
        for (var position = 0; position < mask.Length; position++)
        {
            if (mask[position] is not (0 or 1)) throw new InvalidDataException("Invalid embedding attention mask.");
            if (mask[position] == 0) continue;
            count++;
            for (var dimension = 0; dimension < dimensions; dimension++)
            {
                var value = hidden[position * dimensions + dimension];
                if (!float.IsFinite(value)) throw new InvalidDataException("Non-finite embedding output.");
                pooled[dimension] += value;
            }
        }
        if (count == 0) throw new InvalidDataException("Empty embedding attention mask.");
        var norm = Math.Sqrt(pooled.Sum(value => value * value));
        if (!double.IsFinite(norm) || norm < 1e-12) throw new InvalidDataException("Degenerate embedding output.");
        return pooled.Select(value => (float)(value / norm)).ToArray();
    }

    private void ValidateModel()
    {
        if (!_session.InputMetadata.ContainsKey("input_ids") || !_session.InputMetadata.ContainsKey("attention_mask") ||
            _session.InputMetadata.Any(input => input.Key is not ("input_ids" or "attention_mask" or "token_type_ids") ||
                input.Value.ElementType != typeof(long) || input.Value.Dimensions.Length != 2))
            throw new InvalidDataException("Unsupported embedding model inputs.");
        if (!_session.OutputMetadata.TryGetValue("last_hidden_state", out var output) ||
            output.ElementType != typeof(float) || output.Dimensions.Length != 3 ||
            output.Dimensions[2] > 0 && output.Dimensions[2] != _manifest.Dimensions)
            throw new InvalidDataException("Unsupported embedding model output.");
    }

    private static void ValidateManifest(BundleManifest manifest)
    {
        var e5 = manifest.ModelId == "intfloat/multilingual-e5-small";
        var mini = manifest.ModelId == "sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2";
        if ((!e5 && !mini) || string.IsNullOrWhiteSpace(manifest.Revision) || manifest.Revision.Length > 128 ||
            manifest.Dimensions != 384 || manifest.TokenLimit < 2 || manifest.TokenLimit > (e5 ? 512 : 128) ||
            manifest.QueryPrefix != (e5 ? "query: " : "") || manifest.DocumentPrefix != (e5 ? "passage: " : ""))
            throw new InvalidDataException("Unsupported or invalid embedding manifest settings.");
        ValidateName(manifest.ModelFile);
        ValidateName(manifest.TokenizerFile);
        if (!ValidHash(manifest.ModelSha256) || !ValidHash(manifest.TokenizerSha256))
            throw new InvalidDataException("Bundle requires two SHA256 checksums.");
    }

    private static bool ValidHash(string hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name is "." or ".." ||
            name.IndexOfAny(['/', '\\', ':']) >= 0 || name.Any(character => char.IsControl(character)) ||
            name.EndsWith('.') || name.EndsWith(' '))
            throw new InvalidDataException("Bundle artifacts require simple local filenames.");
    }

    private static byte[] ReadArtifact(string directory, string name, long limit)
    {
        ValidateName(name);
        var path = Path.Combine(directory, name);
        RejectLinks(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 || stream.Length > limit) throw new InvalidDataException("Bundle artifact exceeds its size bound.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static void RejectLinks(string path)
    {
        for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked embedding artifacts and directories are not supported.");
    }

    private static void VerifyHash(byte[] bytes, string expected)
    {
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Embedding artifact SHA256 mismatch.");
    }

    /// <summary>Waits for the running inference without blocking a thread, then releases the ONNX session.</summary>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            _session.Dispose();
        }
        finally { _gate.Release(); }
        // Keep the semaphore alive so already queued callers can observe disposal safely.
    }

    private sealed record BundleManifest(string ModelId, string Revision, int Dimensions, int TokenLimit,
        string QueryPrefix, string DocumentPrefix, string ModelFile, string TokenizerFile,
        string ModelSha256, string TokenizerSha256);
}
