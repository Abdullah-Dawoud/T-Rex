using System.Buffers.Binary;
using System.Text;
using Trex.Core;
using Trex.Core.Artifacts;
using Trex.Core.Integrations;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Trex.Core.Teams;

namespace Trex.Tests;

/// <summary>Planning rules, handoffs, library entries and artifact checks for advertising and video production.</summary>
public class CreativeProductionTests
{
    [Theory]
    [InlineData("Create a 30-second ad for a real estate company", true, false)]
    [InlineData("Make a promo video for our bakery with a voice-over", true, false)]
    [InlineData("Create a 3D walkthrough video of the new tower", true, true)]
    [InlineData("Produce an advertisement using Blender", true, true)]
    [InlineData("Make a video ad, no 3D please", true, false)]
    [InlineData("Create a commercial, 2D only", true, false)]
    [InlineData("اعمل إعلان فيديو لشركة عقارية", true, false)]
    [InlineData("اعمل فيديو ثلاثي الأبعاد لمشروع سكني", true, true)]
    [InlineData("Fix the video player bug in the app", false, false)]
    [InlineData("Model a 3D house", false, true)]
    public void Requests_are_classified_as_production_and_as_explicit_3D_only_when_asked(string request, bool production, bool wants3D)
    {
        Assert.Equal(production, CreativeProduction.IsProduction(request, null));
        Assert.Equal(wants3D, CreativeProduction.Requests3D(request));
    }

    [Fact]
    public void The_creative_team_selection_alone_makes_a_request_a_production()
    {
        var team = JobTeamCatalog.Get("video-cinematography")!;
        Assert.True(CreativeProduction.IsProduction("Prepare the launch material", team));
        Assert.False(CreativeProduction.IsProduction("Prepare the launch material", JobTeamCatalog.Get("software-builder")));
    }

    private static LeaderPlan Plan(params (string Title, string Objective)[] tasks) => new()
    {
        Status = GoalStatus.Continue,
        Tasks = tasks.Select((task, index) => new PlannedTask { Id = $"task-{index + 1:d4}", Title = task.Title, Objective = task.Objective }).ToList(),
    };

    [Fact]
    public void A_plan_with_unrequested_3D_work_is_sent_back_unless_it_gives_a_specific_reason()
    {
        const string request = "Create a 30-second ad for a real estate company";
        var twoD = Plan(("Script", "Write the script and narration"), ("Frames", "Design storyboard frames as PNG images"), ("Edit", "Assemble clips with FFmpeg"));
        Assert.Null(CreativeProduction.Unrequested3D(twoD, request));

        var threeD = Plan(("Script", "Write the script"), ("Building", "Model the building in Blender and render the shots"));
        Assert.Contains("did not ask for 3D", CreativeProduction.Unrequested3D(threeD, request));

        var thin = Plan(("Building", "3D-REQUIRED: too short"));
        Assert.NotNull(CreativeProduction.Unrequested3D(thin, request));
        var justified = Plan(("Building", "3D-REQUIRED: the brief needs a rotating product turntable that 2D images cannot give. Model it in Blender."));
        Assert.Null(CreativeProduction.Unrequested3D(justified, request));

        // The user asked for 3D: nothing is blocked.
        Assert.Null(CreativeProduction.Unrequested3D(threeD, "Create a 3D walkthrough ad"));
    }

    [Fact]
    public void The_leader_guidance_says_whether_3D_is_allowed()
    {
        var without = CreativeProduction.Guidance(false);
        Assert.Contains("Do not plan Blender", without);
        Assert.Contains(CreativeProduction.ThreeDMarker, without);
        var with = CreativeProduction.Guidance(true);
        Assert.Contains("include the 3D team", with);
        Assert.DoesNotContain("Do not plan Blender", with);
    }

    [Fact]
    public void Creative_teams_are_visible_with_roles_tools_a_workflow_skill_and_handoffs_that_carry_provenance()
    {
        var catalog = DepartmentCustomization.Catalog(new TrexSettings(), new ProjectProfile { UseGeneralWork = true });
        foreach (var id in CreativeProduction.CreativeTeamIds)
        {
            var team = Assert.Single(catalog, item => item.Id == id);
            Assert.NotEmpty(team.Workflow);
            Assert.Contains(team.HandoffFields, field => field.StartsWith("Produced by", StringComparison.Ordinal));
            Assert.Contains(team.HandoffFields, field => field.StartsWith("Input artifacts", StringComparison.Ordinal));
        }
        Assert.Contains(catalog.Single(team => team.Id == "voice-sound").Requirements, item => item.Id == "piper-tts");
        Assert.Contains(catalog.Single(team => team.Id == "video-cinematography").Requirements, item => item.Id == "tirex-ad-video-workflow");
        // 3D stays optional for a video team and is described as conditional.
        var video = catalog.Single(team => team.Id == "video-cinematography");
        Assert.DoesNotContain(video.Requirements, item => item.Id == "blender" && item.Level == RequirementLevel.Required);
        Assert.Contains("only when", catalog.Single(team => team.Id == "modeling-animation").Workflow, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["creative-director", "advertising-marketing", "graphic-design-photo", "modeling-animation", "video-cinematography", "voice-sound", "production-qa"],
            CreativeProduction.CreativeTeamIds);
    }

    [Fact]
    public void Creative_library_projects_have_verified_facts_and_real_detection()
    {
        foreach (var id in new[] { "moviepy", "editly", "remotion", "remotion-skills", "kinocut", "piper-tts", "espeak-ng", "kokoro", "comfyui", "comfyui-mcp-server", "imagemagick", "blender-mcp", "cc-blender-skill" })
        {
            var entry = IntegrationCatalog.Get(id) ?? throw new Xunit.Sdk.XunitException("missing " + id);
            Assert.EndsWith("k", entry.Stars.Length > 3 ? entry.Stars[^1..] : "k");
            Assert.NotEmpty(entry.License); Assert.NotEmpty(entry.Concerns); Assert.NotEmpty(entry.LastPush);
            Assert.True(entry.Executable.Length > 0 || entry.PythonModule.Length > 0 || entry.Probeable || entry.Install == IntegrationInstall.Guided, id + " has no way to be detected or installed");
        }
        Assert.Contains("Python", IntegrationCatalog.Get("moviepy")!.Dependencies.First());
        Assert.Equal("piper", IntegrationCatalog.Get("piper-tts")!.PythonModule);
    }

    [Fact]
    public void Python_module_detection_asks_the_real_python()
    {
        using var sandbox = new Sandbox("integration-probe");
        var platform = sandbox.Core().Platform;
        if (platform.FindExecutable("python") is null) return; // no python here: nothing to probe
        Assert.NotNull(IntegrationProbe.PythonModule(platform, "json"));
        Assert.Null(IntegrationProbe.PythonModule(platform, "trex_no_such_module_zz"));
    }

    // ------------------------------------------------------------------ artifact checks
    private static byte[] Box(string type, params byte[][] children)
    {
        var body = children.SelectMany(x => x).ToArray();
        var box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(box, 4); body.CopyTo(box, 8);
        return box;
    }

    private static byte[] Mvhd(uint scale, uint duration)
    {
        var payload = new byte[100]; BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(12), scale); BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(16), duration);
        return Box("mvhd", payload);
    }

    private static byte[] Trak(string handler)
    {
        var hdlr = new byte[24]; Encoding.ASCII.GetBytes(handler).CopyTo(hdlr, 8);
        return Box("trak", Box("mdia", Box("hdlr", hdlr)));
    }

    [Fact]
    public void Media_container_checks_catch_unfinalized_and_truncated_files_and_report_tracks()
    {
        using var sandbox = new Sandbox("media-checks");
        var dir = sandbox.Root;
        var good = Path.Combine(dir, "good.mp4");
        File.WriteAllBytes(good, [.. Box("ftyp", Encoding.ASCII.GetBytes("isom0000")), .. Box("mdat", new byte[2000]), .. Box("moov", Mvhd(1000, 36500), Trak("vide"), Trak("soun"))]);
        var result = ArtifactVerifier.Verify(good);
        Assert.Equal(ArtifactCheck.Valid, result.Check);
        Assert.Contains("36.5 s", result.Detail); Assert.Contains("1 video track", result.Detail); Assert.Contains("1 audio track", result.Detail);

        var silentVideo = Path.Combine(dir, "video-only.mp4");
        File.WriteAllBytes(silentVideo, [.. Box("ftyp", Encoding.ASCII.GetBytes("isom0000")), .. Box("mdat", new byte[2000]), .. Box("moov", Mvhd(1000, 1000), Trak("vide"))]);
        Assert.Contains("0 audio track", ArtifactVerifier.Verify(silentVideo).Detail);

        var unfinalized = Path.Combine(dir, "killed.mp4");
        File.WriteAllBytes(unfinalized, [.. Box("ftyp", Encoding.ASCII.GetBytes("isom0000")), .. Box("mdat", new byte[2000])]);
        Assert.Equal(ArtifactCheck.Invalid, ArtifactVerifier.Verify(unfinalized).Check);

        var cut = Path.Combine(dir, "cut.mp4");
        File.WriteAllBytes(cut, File.ReadAllBytes(good)[..1500]);
        Assert.Equal(ArtifactCheck.Invalid, ArtifactVerifier.Verify(cut).Check);

        var tiny = Path.Combine(dir, "tiny.mp4"); File.WriteAllBytes(tiny, new byte[48]);
        Assert.Equal(ArtifactCheck.Invalid, ArtifactVerifier.Verify(tiny).Check);
    }

    private static byte[] Wav(Func<int, short> sample, int count)
    {
        var data = new byte[count * 2];
        for (var i = 0; i < count; i++) BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2), sample(i));
        var file = new byte[44 + data.Length];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(file, 0); BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)(36 + data.Length));
        Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(file, 8); BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(20), 1); BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(24), 22050); BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28), 44100);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(32), 2); BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(34), 16);
        Encoding.ASCII.GetBytes("data").CopyTo(file, 36); BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(40), (uint)data.Length);
        data.CopyTo(file, 44); return file;
    }

    [Fact]
    public void Audio_checks_reject_silence_and_accept_sound()
    {
        using var sandbox = new Sandbox("audio-checks");
        var tone = Path.Combine(sandbox.Root, "tone.wav");
        File.WriteAllBytes(tone, Wav(i => (short)(Math.Sin(i * 0.1) * 12000), 44100));
        var good = ArtifactVerifier.Verify(tone);
        Assert.Equal(ArtifactCheck.Valid, good.Check); Assert.Contains("2.0 s", good.Detail);

        var silent = Path.Combine(sandbox.Root, "silent.wav");
        File.WriteAllBytes(silent, Wav(_ => 0, 44100));
        var bad = ArtifactVerifier.Verify(silent);
        Assert.Equal(ArtifactCheck.Invalid, bad.Check); Assert.Contains("silent", bad.Detail);

        var broken = Path.Combine(sandbox.Root, "broken.wav"); File.WriteAllBytes(broken, [1, 2, 3, 4, 5]);
        Assert.Equal(ArtifactCheck.Invalid, ArtifactVerifier.Verify(broken).Check);
    }

    [Fact]
    public void Image_and_mesh_checks_cover_jpeg_stl_and_obj()
    {
        using var sandbox = new Sandbox("mesh-checks");
        var jpg = Path.Combine(sandbox.Root, "a.jpg"); File.WriteAllBytes(jpg, [0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0xFF, 0xD9]);
        Assert.Equal(ArtifactCheck.Valid, ArtifactVerifier.Verify(jpg).Check);
        var cut = Path.Combine(sandbox.Root, "b.jpg"); File.WriteAllBytes(cut, [0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 1, 2]);
        Assert.Equal(ArtifactCheck.Invalid, ArtifactVerifier.Verify(cut).Check);
        var obj = Path.Combine(sandbox.Root, "m.obj"); File.WriteAllText(obj, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        Assert.Equal(ArtifactCheck.Valid, ArtifactVerifier.Verify(obj).Check);
        var empty = Path.Combine(sandbox.Root, "e.obj"); File.WriteAllText(empty, "# nothing\n");
        Assert.Equal(ArtifactCheck.Invalid, ArtifactVerifier.Verify(empty).Check);
        var stl = Path.Combine(sandbox.Root, "m.stl"); File.WriteAllText(stl, "solid x\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 1 0\nendloop\nendfacet\nendsolid x\n");
        Assert.Equal(ArtifactCheck.Valid, ArtifactVerifier.Verify(stl).Check);
    }
}
