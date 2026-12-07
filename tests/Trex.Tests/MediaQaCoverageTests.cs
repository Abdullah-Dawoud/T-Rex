using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>
/// Work order item 84: the final media check probed only the newest four files, so a fifth or older file kept whatever delivery state it
/// had with no ffprobe check. Every delivered media file is now checked and records its result, and the note counts them.
/// </summary>
public sealed class MediaQaCoverageTests
{
    [ToolFact("ffmpeg")]
    public async Task A_request_with_six_media_files_reports_the_state_of_all_six()
    {
        var project = Directory.CreateTempSubdirectory("trex-media-qa-").FullName;
        try
        {
            var platform = PlatformFactory.Create(Path.Combine(project, ".home"));
            var runner = new ProcessRunner(platform);
            var source = Path.Combine(project, "source.mp4");
            var made = await runner.RunAsync(new ProcessRequest
            {
                FileName = platform.FindExecutable("ffmpeg")!, Label = "fixture", WorkingDirectory = project,
                Arguments = ["-v", "error", "-f", "lavfi", "-i", "testsrc=duration=2:size=64x64:rate=10", "-pix_fmt", "yuv420p", source],
                Timeout = TimeSpan.FromSeconds(60),
            }, CancellationToken.None);
            Assert.True(made.Succeeded, made.Stderr);

            var session = new Session { Project = project };
            for (var index = 1; index <= 6; index++)
            {
                var path = Path.Combine(project, $"clip{index}.mp4");
                if (index == 6) File.WriteAllText(path, "not a video"); else File.Copy(source, path);
                // clip6 is the oldest file, the one the old four-file window never reached.
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-index));
                session.Artifacts.Add(new Artifact { Kind = ArtifactKind.File, Name = Path.GetFileName(path), Path = path });
            }
            File.Delete(source);

            var note = await MediaQa.VerifyAsync(session, "make some clips", runner, platform, CancellationToken.None);

            Assert.NotNull(note);
            Assert.Contains("Checked 6 media files: 5 passed, 1 failed.", note, StringComparison.Ordinal);
            Assert.All(session.Artifacts, artifact => Assert.NotEqual("", artifact.Verification));
            var broken = session.Artifacts.Single(artifact => artifact.Name == "clip6.mp4");
            Assert.True(broken.Intermediate);
            Assert.StartsWith("Failed the final check", broken.Verification, StringComparison.Ordinal);
        }
        finally { Directory.Delete(project, recursive: true); }
    }
}
