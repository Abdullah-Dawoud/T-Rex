using System.Reflection;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class AttachmentVideoPosterTests
{
    [Fact]
    public async Task Preview_requires_both_file_and_command_permissions_before_discovery()
    {
        var (core, platform, root) = Setup();
        try
        {
            var source = Path.Combine(root, "sample.mp4");
            await File.WriteAllBytesAsync(source, [1, 2, 3]);
            core.Settings.Permissions.ReadFiles = true;
            core.Settings.Permissions.RunCommands = false;
            platform.FindExecutableCalls = 0;

            var result = await AttachmentVideoPoster.LoadAsync(core, source, default);

            Assert.Null(result.PosterPath);
            Assert.Null(result.Duration);
            Assert.Contains("Read files and Run commands", result.Detail);
            Assert.Equal(0, platform.FindExecutableCalls);
            Assert.False(Directory.Exists(Path.Combine(core.Platform.Paths.CacheRoot, "attachment-video-previews")));
        }
        finally { core.Runner.StopAll(); }
    }

    [Fact]
    public async Task Missing_local_FFmpeg_tools_returns_actionable_fallback()
    {
        var (core, platform, root) = Setup();
        try
        {
            var source = Path.Combine(root, "sample.mp4");
            await File.WriteAllBytesAsync(source, [1, 2, 3]);
            core.Settings.Permissions.ReadFiles = true;
            core.Settings.Permissions.RunCommands = true;
            platform.FindExecutableCalls = 0;

            var result = await AttachmentVideoPoster.LoadAsync(core, source, default);

            Assert.Null(result.PosterPath);
            Assert.Null(result.Duration);
            Assert.Contains("Install FFmpeg locally", result.Detail);
            Assert.Equal(2, platform.FindExecutableCalls);
            Assert.False(Directory.Exists(Path.Combine(core.Platform.Paths.CacheRoot, "attachment-video-previews")));
        }
        finally { core.Runner.StopAll(); }
    }

    [Fact]
    public async Task Pre_cancelled_preview_starts_no_tool_discovery()
    {
        var (core, platform, root) = Setup();
        try
        {
            var source = Path.Combine(root, "sample.mp4");
            await File.WriteAllBytesAsync(source, [1, 2, 3]);
            core.Settings.Permissions.ReadFiles = true;
            core.Settings.Permissions.RunCommands = true;
            platform.FindExecutableCalls = 0;
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            var result = await AttachmentVideoPoster.LoadAsync(core, source, cancellation.Token);

            Assert.Null(result.PosterPath);
            Assert.Contains("cancelled", result.Detail, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, platform.FindExecutableCalls);
        }
        finally { core.Runner.StopAll(); }
    }

    [Fact]
    public async Task Installed_local_FFmpeg_creates_bounded_poster_and_real_duration()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-video-preview-integration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(root, "home")));
        try
        {
            var ffmpeg = core.Platform.FindExecutable("ffmpeg");
            var ffprobe = core.Platform.FindExecutable("ffprobe");
            if (ffmpeg is null || ffprobe is null) return;

            var source = Path.Combine(root, "fixture.mp4");
            var generated = await core.Runner.RunAsync(new ProcessRequest
            {
                FileName = ffmpeg,
                Arguments = ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=10",
                    "-t", "2", "-c:v", "mpeg4", "-threads", "1", "-pix_fmt", "yuv420p", source],
                WorkingDirectory = root,
                Timeout = TimeSpan.FromSeconds(12),
                Label = "test_video_fixture",
            });
            Assert.True(generated.Succeeded, generated.Stderr);
            core.Settings.Permissions.ReadFiles = true;
            core.Settings.Permissions.RunCommands = true;

            var result = await AttachmentVideoPoster.LoadAsync(core, source, default);

            Assert.True(result.PosterPath is not null, result.Detail);
            Assert.True(File.Exists(result.PosterPath));
            Assert.InRange(new FileInfo(result.PosterPath).Length, 4, 256 * 1024);
            Assert.NotNull(result.Duration);
            Assert.InRange(result.Duration.Value.TotalSeconds, 1.9, 2.1);
            var bytes = await File.ReadAllBytesAsync(result.PosterPath);
            Assert.Equal(new byte[] { 0xFF, 0xD8 }, bytes[..2]);
            Assert.Equal(new byte[] { 0xFF, 0xD9 }, bytes[^2..]);

            var cached = await AttachmentVideoPoster.LoadAsync(core, source, default);
            Assert.Equal(result.PosterPath, cached.PosterPath);
            Assert.InRange(cached.Duration!.Value.TotalSeconds, 1.9, 2.1);
        }
        finally { core.Runner.StopAll(); }
    }

    private static (TrexCore Core, PlatformProxy Platform, string Root) Setup()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-video-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var platform = DispatchProxy.Create<IPlatformService, PlatformProxy>();
        var proxy = (PlatformProxy)(object)platform;
        proxy.Inner = PlatformFactory.Create(Path.Combine(root, "home"));
        var core = new TrexCore(platform);
        return (core, proxy, root);
    }

    public class PlatformProxy : DispatchProxy
    {
        public IPlatformService Inner = null!;
        public int FindExecutableCalls { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IPlatformService.FindExecutable))
            {
                FindExecutableCalls++;
                return null;
            }
            return method.Invoke(Inner, args);
        }
    }
}
