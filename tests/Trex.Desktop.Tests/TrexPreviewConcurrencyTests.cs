using System.Collections.Concurrent;
using Trex.Core.Attachments;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TrexPreviewConcurrencyTests
{
    [AvaloniaFact]
    public async Task Finished_decoders_release_capacity_before_their_UI_continuation_runs()
    {
        var bytes = StaticSvgRenderer.Render("<svg width='64' height='64'><rect width='64' height='64' fill='#0000ff'/></svg>", default);
        var path = Path.Combine(Path.GetTempPath(), "trex-preview-capacity-" + Guid.NewGuid().ToString("N") + ".png");
        await File.WriteAllBytesAsync(path, bytes);
        var deferred = new DeferredContext();
        var original = SynchronizationContext.Current;
        Task<ImagePreview> first, second;
        try
        {
            SynchronizationContext.SetSynchronizationContext(deferred);
            first = ImagePreview.LoadAsync(path, default);
            second = ImagePreview.LoadBytesAsync(bytes, default);
        }
        finally { SynchronizationContext.SetSynchronizationContext(original); }
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (deferred.Count < 2 && DateTime.UtcNow < deadline) await Task.Delay(10);
            Assert.Equal(2, deferred.Count);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var third = await ImagePreview.LoadBytesAsync(bytes, timeout.Token);
            Assert.Equal("64 × 64 pixels", third.Dimensions);
        }
        finally
        {
            deferred.Drain();
            foreach (var preview in await Task.WhenAll(first, second)) preview.Dispose();
            File.Delete(path);
        }
    }

    private sealed class DeferredContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _pending = new();
        public int Count => _pending.Count;
        public override void Post(SendOrPostCallback callback, object? state) => _pending.Enqueue((callback, state));
        public void Drain() { while (_pending.TryDequeue(out var item)) item.Callback(item.State); }
    }
}
