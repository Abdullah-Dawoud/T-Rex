using Trex.Desktop.Ui;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;
using System.IO;

namespace Trex.Desktop.Pages;

/// <summary>A local static image viewer. Decoding is bounded and happens off the UI thread.</summary>
public sealed class ImagePreview : UserControl, IDisposable
{
    private static readonly SemaphoreSlim Decoders = new(2);
    private const int ThumbnailMaxEdge = 192;
    private const int ThumbnailCacheCapacity = 64;
    private const long ThumbnailCacheBytes = 4 * 1024 * 1024;
    private static readonly object ThumbnailCacheGate = new();
    private static readonly LinkedList<ThumbnailCacheEntry> ThumbnailCacheLru = [];
    private static readonly Dictionary<ThumbnailCacheKey, LinkedListNode<ThumbnailCacheEntry>> ThumbnailCache = new(ThumbnailCacheKeyComparer.Instance);
    private static long _thumbnailCacheSize;
    private readonly Bitmap _bitmap;
    private readonly Image _image;
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _scale;
    private readonly int _width;
    private readonly int _height;
    private double _zoom = 1;
    private bool _fit = true;
    private bool _thumbnail;
    private Point? _drag;
    private Vector _offset;
    public string Dimensions => $"{_width} × {_height} pixels";
    public double Zoom => _zoom;

    private ImagePreview(Bitmap bitmap, int width, int height)
    {
        _bitmap = bitmap; _width = width; _height = height;
        _image = new Image { Source = bitmap, Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        _scroll = new ScrollViewer { Content = _image, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 160 };
        _scale = Kit.Text("Fit", "caption");
        var header = Kit.Column(4, Kit.Text(Dimensions, "caption"), Kit.Wrap(
            Kit.Button("−", () => SetZoom(_zoom / 1.25), "subtle"),
            Kit.Button("+", () => SetZoom(_zoom * 1.25), "subtle"),
            Kit.Button("Fit", Fit, "subtle"),
            Kit.Button("100%", () => SetZoom(1), "subtle"), _scale));
        header.Children.Add(Kit.Button("Copy preview image", () => _ = CopyImageAsync(), "subtle", Icons.Copy));
        var dock = new DockPanel(); DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header); dock.Children.Add(_scroll);
        Content = dock;
        _scroll.SizeChanged += (_, _) => { if (_fit) ApplyFit(); };
        _image.PointerPressed += (_, e) =>
        {
            if (_thumbnail || !e.GetCurrentPoint(_image).Properties.IsLeftButtonPressed) return;
            _drag = e.GetPosition(_scroll); _offset = _scroll.Offset; e.Pointer.Capture(_image); e.Handled = true;
        };
        _image.PointerMoved += (_, e) => { if (_drag is { } start) { _scroll.Offset = _offset - (e.GetPosition(_scroll) - start); e.Handled = true; } };
        _image.PointerReleased += (_, e) => { _drag = null; e.Pointer.Capture(null); };
        _image.PointerCaptureLost += (_, _) => _drag = null;
        _scroll.PointerWheelChanged += (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            SetZoom(_zoom * (e.Delta.Y > 0 ? 1.25 : .8)); e.Handled = true;
        };
        Avalonia.Automation.AutomationProperties.SetName(_image, $"Image preview, {Dimensions}. Drag to pan; Control plus mouse wheel zooms.");
    }

    public static async Task<ImagePreview> LoadAsync(string path, CancellationToken token, int maxEdge = 2048)
    {
        // Decoder capacity belongs to background work, not a window's pending UI continuation.
        var decoded = await Task.Run(async () =>
        {
            await Decoders.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                Trex.Core.Memory.MemorySelectedFiles.DemandRegular(path);
                var fullPath = Path.GetFullPath(path);
                var file = new FileInfo(fullPath);
                if (file.Length > Trex.Core.Attachments.FilePreviewService.MaxPreviewBytes) throw new InvalidDataException("Image preview size limit is 32 MB.");
                using var sourceAccess = File.OpenRead(fullPath);
                var cacheable = maxEdge <= ThumbnailMaxEdge;
                var cacheKey = new ThumbnailCacheKey(fullPath, file.Length, file.LastWriteTimeUtc.Ticks, Math.Clamp(maxEdge, 64, ThumbnailMaxEdge));
                if (cacheable && TryGetThumbnail(cacheKey, out var cached, out var cachedWidth, out var cachedHeight))
                {
                    token.ThrowIfCancellationRequested();
                    using var thumbnailStream = new MemoryStream(cached, writable: false);
                    var thumbnail = new Bitmap(thumbnailStream);
                    if (token.IsCancellationRequested) { thumbnail.Dispose(); token.ThrowIfCancellationRequested(); }
                    return (bitmap: thumbnail, Width: cachedWidth, Height: cachedHeight);
                }
                using var codec = SKCodec.Create(path) ?? throw new InvalidDataException("Unsupported or malformed image.");
                var info = codec.Info;
                if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > 64_000_000) throw new InvalidDataException("Image dimension limit is 64 million pixels.");
                using var stream = File.OpenRead(path);
                var decodeWidth = Math.Max(1, (int)(info.Width * Math.Min(1d, Math.Clamp(maxEdge, 64, 2048) / (double)Math.Max(info.Width, info.Height))));
                var bitmap = Bitmap.DecodeToWidth(stream, decodeWidth);
                if (token.IsCancellationRequested) { bitmap.Dispose(); token.ThrowIfCancellationRequested(); }
                if (cacheable)
                {
                    try
                    {
                        using var encoded = new MemoryStream();
                        bitmap.Save(encoded, PngBitmapEncoderOptions.Default);
                        if (encoded.Length <= ThumbnailCacheBytes)
                            StoreThumbnail(cacheKey, encoded.ToArray(), info.Width, info.Height);
                    }
                    catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException) { }
                }
                return (bitmap: bitmap, Width: info.Width, Height: info.Height);
            }
            finally { Decoders.Release(); }
        }, token);
        if (token.IsCancellationRequested) { decoded.bitmap.Dispose(); token.ThrowIfCancellationRequested(); }
        return new ImagePreview(decoded.bitmap, decoded.Width, decoded.Height);
    }

    private static bool TryGetThumbnail(ThumbnailCacheKey key, out byte[] bytes, out int width, out int height)
    {
        lock (ThumbnailCacheGate)
        {
            if (!ThumbnailCache.TryGetValue(key, out var node))
            {
                bytes = []; width = height = 0; return false;
            }
            ThumbnailCacheLru.Remove(node);
            ThumbnailCacheLru.AddFirst(node);
            bytes = node.Value.Encoded;
            width = node.Value.Width;
            height = node.Value.Height;
            return true;
        }
    }

    private static void StoreThumbnail(ThumbnailCacheKey key, byte[] encoded, int width, int height)
    {
        if (encoded.Length == 0 || encoded.Length > ThumbnailCacheBytes) return;
        lock (ThumbnailCacheGate)
        {
            if (ThumbnailCache.Remove(key, out var old))
            {
                ThumbnailCacheLru.Remove(old);
                _thumbnailCacheSize -= old.Value.Encoded.Length;
            }
            var entry = new ThumbnailCacheEntry(key, encoded, width, height);
            var node = ThumbnailCacheLru.AddFirst(entry);
            ThumbnailCache[key] = node;
            _thumbnailCacheSize += encoded.Length;
            while (ThumbnailCache.Count > ThumbnailCacheCapacity || _thumbnailCacheSize > ThumbnailCacheBytes)
            {
                var last = ThumbnailCacheLru.Last!;
                ThumbnailCacheLru.RemoveLast();
                ThumbnailCache.Remove(last.Value.Key);
                _thumbnailCacheSize -= last.Value.Encoded.Length;
            }
        }
    }

    private sealed record ThumbnailCacheEntry(ThumbnailCacheKey Key, byte[] Encoded, int Width, int Height);
    private readonly record struct ThumbnailCacheKey(string FullPath, long Length, long LastWriteTicks, int MaxEdge);
    private sealed class ThumbnailCacheKeyComparer : IEqualityComparer<ThumbnailCacheKey>
    {
        public static ThumbnailCacheKeyComparer Instance { get; } = new();
        private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        public bool Equals(ThumbnailCacheKey x, ThumbnailCacheKey y) => PathComparer.Equals(x.FullPath, y.FullPath)
            && x.Length == y.Length && x.LastWriteTicks == y.LastWriteTicks && x.MaxEdge == y.MaxEdge;
        public int GetHashCode(ThumbnailCacheKey value) => HashCode.Combine(PathComparer.GetHashCode(value.FullPath), value.Length, value.LastWriteTicks, value.MaxEdge);
    }

    public static async Task<ImagePreview> LoadSvgAsync(string path, CancellationToken token)
    {
        var result = await Task.Run(async () =>
        {
            Trex.Core.Memory.MemorySelectedFiles.DemandRegular(path);
            if (new FileInfo(path).Length > Trex.Core.Attachments.PreviewLimits.MaxSvgCharacters * 4L) throw new InvalidDataException("SVG preview exceeds its size limit.");
            var source = await File.ReadAllTextAsync(path, token);
            var bytes = StaticSvgRenderer.Render(source, token);
            using var stream = new MemoryStream(bytes); var bitmap = new Bitmap(stream);
            return (bitmap, bitmap.PixelSize.Width, bitmap.PixelSize.Height);
        }, token);
        if (token.IsCancellationRequested) { result.bitmap.Dispose(); token.ThrowIfCancellationRequested(); }
        return new ImagePreview(result.bitmap, result.Width, result.Height);
    }

    public static async Task<ImagePreview> LoadBytesAsync(byte[] bytes, CancellationToken token, bool fullResolution = false, int maxEdge = 2048)
    {
        var result = await Task.Run(async () =>
        {
            await Decoders.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                if (bytes.Length > Trex.Core.Attachments.FilePreviewService.MaxPreviewBytes) throw new InvalidDataException("Image preview size limit is 32 MB.");
                using var stream = new MemoryStream(bytes, writable: false);
                using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("Unsupported image bytes.");
                var info = codec.Info;
                if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > 64_000_000) throw new InvalidDataException("Image dimension limit is 64 million pixels.");
                using var decode = new MemoryStream(bytes, writable: false);
                var bitmap = Bitmap.DecodeToWidth(decode, fullResolution ? info.Width : Math.Max(1, (int)(info.Width * Math.Min(1d, Math.Clamp(maxEdge, 64, 2048) / (double)Math.Max(info.Width, info.Height)))));
                return (bitmap, info.Width, info.Height);
            }
            finally { Decoders.Release(); }
        }, token);
        if (token.IsCancellationRequested) { result.bitmap.Dispose(); token.ThrowIfCancellationRequested(); }
        return new ImagePreview(result.bitmap, result.Width, result.Height);
    }

    public void SetZoom(double zoom) { _fit = false; ApplyZoom(Math.Clamp(zoom, .02, 8)); }
    private async Task CopyImageAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try
        {
            var item = new DataTransferItem(); item.SetBitmap(_bitmap);
            var transfer = new DataTransfer(); transfer.Add(item);
            await clipboard.SetDataAsync(transfer);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException) { _scale.Text = "Clipboard unavailable"; }
    }
    public void Fit() { _fit = true; ApplyFit(); }
    public void ShowThumbnail(string? accessibleName = null)
    {
        _thumbnail = true; _fit = false; _scroll.Content = null;
        _image.Width = double.NaN; _image.Height = double.NaN; _image.Stretch = Stretch.Uniform;
        _image.HorizontalAlignment = HorizontalAlignment.Stretch; _image.VerticalAlignment = VerticalAlignment.Stretch;
        Content = _image;
        Avalonia.Automation.AutomationProperties.SetName(_image, (accessibleName ?? "Verified storyboard poster") + ", " + Dimensions);
    }
    private void ApplyFit()
    {
        if (_scroll.Bounds.Width <= 0 || _scroll.Bounds.Height <= 0) return;
        ApplyZoom(Math.Min(1, Math.Min((_scroll.Bounds.Width - 20) / _width, (_scroll.Bounds.Height - 20) / _height)));
    }
    private void ApplyZoom(double value) { _zoom = Math.Max(.001, value); _image.Width = _width * _zoom; _image.Height = _height * _zoom; _scale.Text = $"{_zoom:P0}"; }
    public void Dispose() { _image.Source = null; _bitmap.Dispose(); }
}
