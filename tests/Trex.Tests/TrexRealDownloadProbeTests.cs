using System.Net;
using System.Text.Json;
using Trex.Core.Downloads;
using Xunit.Sdk;

namespace Trex.Tests;

public sealed class TrexRealDownloadProbeFactAttribute : FactAttribute
{
    public TrexRealDownloadProbeFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("TREX_VERIFY_REAL_MODEL_TRANSFER") != "1")
            Skip = "Set TREX_VERIFY_REAL_MODEL_TRANSFER=1 to opt into the bounded live model-transfer probe.";
    }
}

public sealed class TrexRealDownloadProbeTests
{
    private const long ProbeLimit = 1024 * 1024;
    private static string ProfilePath
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
            return Path.Combine((root ?? throw new InvalidOperationException("Run from the repository checkout.")).FullName, ".tmp", "trex-recovery-review", "home");
        }
    }
    private const string ModelUrl = "https://huggingface.co/Comfy-Org/stable-diffusion-1.5/resolve/96a4eb63b0056942bd4c59222cdd5e6e2c9d0f89/v1-5-pruned-emaonly-fp16.safetensors";
    private const string ModelHash = "e9476a13728cd75d8279f6ec8bad753a66a1957ca375a1464dc63b37db6e3916";
    private const long ModelBytes = 2132696762;
    private const string ModelLicense = "Stable Diffusion 1.5 FP16: CreativeML Open RAIL-M, including use restrictions. Review https://huggingface.co/Comfy-Org/stable-diffusion-1.5 and https://github.com/Comfy-Org/ComfyUI before accepting.";

    [TrexRealDownloadProbeFact]
    public async Task Real_model_transfer_cancels_within_one_mib_and_leaves_visible_partial_evidence()
    {
        var configuredHome = Environment.GetEnvironmentVariable("TREX_DOWNLOAD_PROBE_HOME");
        Assert.False(string.IsNullOrWhiteSpace(configuredHome), "Set TREX_DOWNLOAD_PROBE_HOME to the one approved probe profile.");
        Assert.Equal(Path.GetFullPath(ProfilePath), Path.GetFullPath(configuredHome!));

        Directory.CreateDirectory(ProfilePath);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var handler = new BoundedProbeHandler(cancellation, ProbeLimit);
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var manager = new DownloadManager(ProfilePath, http);
        var id = "trex-model-probe-" + Guid.NewGuid().ToString("N");
        var destination = Path.Combine(ProfilePath, "probe-artifacts", id + ".safetensors");
        var request = new DownloadRequest(id, "Stable Diffusion 1.5 FP16 model", "Optional local image generation model transfer probe",
            "Comfy Org", new Uri(ModelUrl), ModelLicense, ModelBytes, destination, ModelHash);
        var progress = new InlineProgress(bytes => { if (bytes >= ProbeLimit) cancellation.Cancel(); });
        var operation = manager.Start(request, cancellation.Token, progress);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.Completion);

        var partialPath = destination + ".partial";
        var partialBytes = File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
        var ledgerPath = Path.Combine(ProfilePath, "downloads", "downloads.json");
        var evidence = new
        {
            Id = id,
            Source = ModelUrl,
            ExpectedSha256 = ModelHash,
            ExpectedBytes = ModelBytes,
            BytesReadFromNetwork = handler.BytesRead,
            PartialBytes = partialBytes,
            State = operation.Snapshot.State.ToString(),
            LedgerPath = ledgerPath,
            CapturedAt = DateTimeOffset.UtcNow
        };
        await File.WriteAllTextAsync(Path.Combine(ProfilePath, "probe-evidence.json"), JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));

        Assert.Equal(ProbeLimit, handler.BytesRead);
        Assert.InRange(partialBytes, 0, ProbeLimit);
        Assert.Equal(DownloadState.Cancelled, operation.Snapshot.State);
        Assert.True(File.Exists(ledgerPath));
        Assert.False(File.Exists(destination));
    }

    private sealed class InlineProgress(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    private sealed class BoundedProbeHandler(CancellationTokenSource cancellation, long limit) : DelegatingHandler(new HttpClientHandler())
    {
        public long BytesRead { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var originalContent = response.Content;
            var headers = originalContent.Headers.ToArray();
            var stream = await originalContent.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var boundedContent = new StreamContent(new CappedReadStream(stream, limit, cancellation, bytes => BytesRead = bytes));
            foreach (var header in headers) boundedContent.Headers.TryAddWithoutValidation(header.Key, header.Value);
            response.Content = boundedContent;
            return response;
        }
    }

    private sealed class CappedReadStream(Stream inner, long limit, CancellationTokenSource cancellation, Action<long> onRead) : Stream
    {
        private long _read;
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var remaining = limit - _read;
            if (remaining <= 0) { cancellation.Cancel(); return 0; }
            var count = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, remaining)], cancellationToken).ConfigureAwait(false);
            _read += count;
            onRead(_read);
            if (_read >= limit) cancellation.Cancel();
            return count;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
        public override ValueTask DisposeAsync() => inner.DisposeAsync();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
