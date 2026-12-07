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

    [Fact]
    public async Task A_media_file_that_vanished_is_skipped_and_the_check_completes()
    {
        // Work order item 86: the candidate list read each file's time with no guard, so a file removed mid-check threw out of the check.
        var project = Directory.CreateTempSubdirectory("trex-media-vanished-").FullName;
        try
        {
            var platform = PlatformFactory.Create(Path.Combine(project, ".home"));
            var kept = Path.Combine(project, "kept.mp4");
            File.WriteAllBytes(kept, new byte[2048]);
            var session = new Session { Project = project };
            session.Artifacts.Add(new Artifact { Kind = ArtifactKind.File, Name = "gone.mp4", Path = Path.Combine(project, "gone.mp4") });
            session.Artifacts.Add(new Artifact { Kind = ArtifactKind.File, Name = "kept.mp4", Path = kept });

            Assert.Null(MediaQa.SavedAt(Path.Combine(project, "gone.mp4")));
            var note = await MediaQa.VerifyAsync(session, "make a clip", new ProcessRunner(platform), platform, CancellationToken.None, () => null);

            Assert.Equal(MediaQa.NotVerifiedNote(1), note);
        }
        finally { Directory.Delete(project, recursive: true); }
    }

    [Fact]
    public async Task Without_ffprobe_the_summary_says_the_media_check_could_not_run()
    {
        // Work order item 85: a missing ffprobe returned null, which reads as "nothing to check".
        var project = Directory.CreateTempSubdirectory("trex-media-noprobe-").FullName;
        try
        {
            var platform = PlatformFactory.Create(Path.Combine(project, ".home"));
            var clip = Path.Combine(project, "final.mp4");
            File.WriteAllBytes(clip, new byte[2048]);
            var session = new Session { Project = project };
            session.Artifacts.Add(new Artifact { Kind = ArtifactKind.File, Name = "final.mp4", Path = clip });

            var note = await MediaQa.VerifyAsync(session, "make a clip", new ProcessRunner(platform), platform, CancellationToken.None, () => null);

            Assert.Equal(MediaQa.NotVerifiedNote(1), note);
            Assert.Contains("could not run because ffprobe is not installed", note, StringComparison.Ordinal);
            Assert.Equal("", session.Artifacts[0].Verification);
        }
        finally { Directory.Delete(project, recursive: true); }
    }
}
