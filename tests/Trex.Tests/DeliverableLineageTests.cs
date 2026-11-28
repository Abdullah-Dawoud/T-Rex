using System.Diagnostics;
using Trex.Core.Orchestration;
using Trex.Core.Runtime;
using Trex.Core.Sessions;

namespace Trex.Tests;

/// <summary>Test renders are never delivered, the verified newest file is, and stray console windows are found.</summary>
public sealed class DeliverableLineageTests
{
    [Theory]
    [InlineData("test.mp4", true)]
    [InlineData("out/test_render.mp4", true)]
    [InlineData("final_test.mp4", true)]
    [InlineData("_tmp/final.mp4", true)]
    [InlineData("_test/final.mp4", true)]
    [InlineData("renders/tmp/clip.mp4", true)]
    [InlineData("scratch-01.wav", true)]
    [InlineData("ad_35s_final.mp4", false)]
    [InlineData("out/launch-video.mp4", false)]
    [InlineData("contest.mp4", false)]
    [InlineData("latest.mp4", false)]
    public void A_test_or_temporary_render_is_recognised_by_name_or_folder(string path, bool scratch) =>
        Assert.Equal(scratch, ArtifactDelivery.IsScratch(path));

    [Fact]
    public void The_newest_verified_file_leads_and_a_test_file_never_does()
    {
        var project = Path.Combine(Path.GetTempPath(), "trex-lineage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        try
        {
            var test = Path.Combine(project, "test.mp4");
            var final = Path.Combine(project, "ad_35s_final.mp4");
            File.WriteAllBytes(test, new byte[64]);
            File.WriteAllBytes(final, new byte[4096]);
            var session = new Session { Project = project };
            // The broken early render sorts first by name and was marked as a finished task output.
            session.Artifacts.Add(new Artifact { Kind = ArtifactKind.File, Name = "test.mp4", Path = test, Intermediate = false });
            session.Artifacts.Add(new Artifact { Kind = ArtifactKind.File, Name = "ad_35s_final.mp4", Path = final, Verification = "ffprobe verified: 35.1 s, video+audio" });
            Assert.Equal(final, ArtifactDelivery.Files(session)[0].Path);
            Assert.Equal(final, ArtifactDelivery.Primary(session)?.Path);
            Assert.True(ArtifactDelivery.IsNoise(test, project));
        }
        finally { Directory.Delete(project, true); }
    }

    [Fact]
    public void Observed_scratch_files_are_tagged_intermediate_even_when_their_task_succeeded()
    {
        var project = Path.Combine(Path.GetTempPath(), "trex-lineage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(project, "_tmp"));
        try
        {
            var scratch = Path.Combine(project, "_tmp", "probe.mp4");
            File.WriteAllBytes(scratch, new byte[128]);
            var session = new Session { Project = project };
            Assert.True(ArtifactDelivery.Observe(session, scratch, null, intermediate: false));
            Assert.True(Assert.Single(session.Artifacts).Intermediate);
            Assert.Null(ArtifactDelivery.Primary(session));
        }
        finally { Directory.Delete(project, true); }
    }

    [Theory]
    [InlineData("Make a 35 second ad", 35.0)]
    [InlineData("a 35s promo video", 35.0)]
    [InlineData("create a 12.5-second intro", 12.5)]
    [InlineData("make a promo video", null)]
    public void The_requested_length_is_read_from_the_request(string request, double? seconds) =>
        Assert.Equal(seconds, MediaQa.RequestedSeconds(request));

    [Fact]
    public void A_final_check_needs_a_readable_file_the_right_streams_and_about_the_asked_length()
    {
        Assert.True(MediaQa.Judge(new(true, 35.2, true, true), expectVideo: true, 35).Pass);
        Assert.False(MediaQa.Judge(new(true, 0, true, true), true, 35).Pass);
        Assert.False(MediaQa.Judge(new(true, 35, false, true), true, 35).Pass);
        Assert.False(MediaQa.Judge(new(false, 0, false, false, "ffprobe could not read the file"), true, null).Pass);
        var shortClip = MediaQa.Judge(new(true, 4.8, true, true), true, 35);
        Assert.False(shortClip.Pass);
        Assert.Contains("does not match", shortClip.Detail);
        Assert.True(MediaQa.Judge(new(true, 4.8, true, true), true, null).Pass);
    }

    [Fact]
    public async Task A_child_process_is_found_as_a_descendant_of_its_parent_so_its_console_can_be_hidden()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var child = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c ping -n 6 127.0.0.1 >nul")
        { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            for (var attempt = 0; attempt < 20 && !ConsoleWindowGuard.Descendants([Environment.ProcessId]).Contains(child.Id); attempt++) await Task.Delay(100);
            Assert.Contains(child.Id, ConsoleWindowGuard.Descendants([Environment.ProcessId]));
            Assert.DoesNotContain(Environment.ProcessId, ConsoleWindowGuard.Descendants([child.Id]));
        }
        finally { try { child.Kill(true); } catch (InvalidOperationException) { } }
    }

    [Fact]
    public void A_plain_question_with_listed_choices_becomes_a_structured_card()
    {
        var text = "I can build this two ways.\nWhich format do you want?\n1. MP4: widest support\n2. WebM: smaller file\n3. GIF";
        Assert.True(RequestEngine.TryPlainQuestion(text, "Planner", "t1", out var pending));
        var question = Assert.Single(pending!.Questions);
        Assert.Equal("Which format do you want?", question.Prompt);
        Assert.Equal(["MP4", "WebM", "GIF"], question.Options.Select(option => option.Label));
        Assert.Equal("widest support", question.Options[0].Description);
        Assert.False(question.MultiSelect);
    }

    [Theory]
    [InlineData("All done. The video is in out/final.mp4.")]
    [InlineData("Which format do you want?")]
    [InlineData("Findings:\n- one\n- two\nThat is all.")]
    [InlineData("Steps:\n1. Open the file\n2. Save it")]
    public void A_normal_reply_is_never_turned_into_a_question(string text) =>
        Assert.False(RequestEngine.TryPlainQuestion(text, "Planner", "t1", out _));
}
