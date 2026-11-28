using Trex.Core.Attachments;
using Xunit;

namespace Trex.Tests;

public sealed class ProductionToolTests
{
    [Fact]
    public void Blender_exported_glb_keeps_each_parts_material_color_for_the_preview()
    {
        // Fixture: compound.blend (four boxes) exported by Blender 4.5.13 with the preview's own export call.
        var mesh = StlMesh.ReadGltf(Path.Combine(AppContext.BaseDirectory, "Fixtures", "blender-four-colored-boxes.glb"), default);
        Assert.Equal(48, mesh.TriangleCount); // 4 boxes x 12 triangles
        var colors = mesh.Preview.Select(triangle => triangle.Color).Distinct().Order().ToArray();
        Assert.Equal(new uint[] { 0xFF0000FF, 0xFF00A000, 0xFFFF0000, 0xFFFFFF00 }, colors); // blue, green, red, yellow
    }

    [Fact]
    public void Ordinary_scene_selects_Blender_and_keeps_financial_district_routine()
    {
        const string request = "Create a 3D scene of a financial district pavilion with concrete construction materials.";
        var team = Trex.Core.Teams.JobTeamCatalog.Get("modeling-animation")!;
        var intent = Trex.Core.Orchestration.RequestClassifier.Classify(request);
        Assert.Equal(Trex.Core.Orchestration.RequestKind.Build, intent.Kind);
        Assert.Contains(Trex.Core.Connections.ProductionTools.RequiredFor(team, request), tool => tool.Id == "blender");
        Assert.False(Trex.Core.Teams.DepartmentExecution.Resolve(team, intent, ["pavilion.blend"], taskDescription: request).RequiresFreshReview);
        const string purchase = "Buy the production materials for this scene.";
        Assert.True(Trex.Core.Teams.DepartmentExecution.Resolve(team, Trex.Core.Orchestration.RequestClassifier.Classify(purchase), taskDescription: purchase).RequiresFreshReview);
    }
    [Theory]
    [InlineData("Render the scene in Blender and export a video", true)]
    [InlineData("Create scene.blend", true)]
    [InlineData("Trim a video using FFmpeg", false)]
    public void Blender_selection_is_distinct_from_generic_media_routing(string request, bool requiresBlender)
    {
        Assert.Equal(requiresBlender, Trex.Core.Connections.ProductionTools.RequestsBlender(request));
    }

    [Fact]
    public void Windows_managed_runtimes_resolve_without_PATH_and_conversation_tools_follow_the_team()
    {
        using var box = new Sandbox("managed-production");
        if (box.Platform.Os != Trex.Core.Platform.OsKind.Windows) return;
        var core = box.Core();
        var root = Path.Combine(box.Platform.Paths.DataRoot, "runtimes", "production");
        var profile = new Trex.Core.Settings.ProjectProfile { Path = box.Project };
        foreach (var id in new[] { "blender", "freecad", "openscad", "ffmpeg" })
        {
            var tool = Trex.Core.Connections.ProductionTools.FindDefinition(id)!;
            var executable = Path.Combine(root, id, tool.Portable?.Executable ?? "bin/ffmpeg.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
            File.WriteAllBytes(executable, []);
            var status = core.ProductionTools.Inspect(tool);
            Assert.True(status.Managed);
            Assert.Equal(Path.GetFullPath(executable), Path.GetFullPath(status.Executable!));
        }
        var team = Trex.Core.Teams.JobTeamCatalog.Get("modeling-animation");
        Assert.Empty(core.ProductionTools.AgentTools(profile));
        Assert.Equal(new[] { "blender" }, Trex.Core.Connections.ProductionTools.RequiredFor(team, "").Select(tool => tool.Id));
        var blender = Trex.Core.Connections.ProductionTools.FindDefinition("blender")!;
        Assert.Equal(Trex.Core.Teams.RequirementState.NeedsPermission,
            core.ProductionTools.Resolve(blender, profile, core.Settings.Permissions, []).State);
        profile.ProductionToolGrants.Add("blender");
        core.SettingsStore.SaveProject(profile);
        Assert.Contains("blender", core.SettingsStore.LoadProject(profile.Path).ProductionToolGrants);
        Assert.Contains("blender.exe", core.ProductionTools.AgentContext(profile, team));
    }

    [Fact]
    public async Task Partial_managed_tool_can_be_removed_and_detected_install_does_not_imply_agent_access()
    {
        using var box = new Sandbox("production-repair");
        if (box.Platform.Os != Trex.Core.Platform.OsKind.Windows || box.Platform.Architecture != "x64") return;
        var core = box.Core();
        var blender = Trex.Core.Connections.ProductionTools.FindDefinition("blender")!;
        var target = Path.Combine(box.Home, "runtimes", "production", blender.Id);
        Directory.CreateDirectory(target);
        Assert.True(core.ProductionTools.Inspect(blender).PartialManagedInstallation);
        await core.ProductionTools.RemoveAsync(blender.Id, CancellationToken.None);
        Assert.False(Directory.Exists(target));

        var executable = Path.Combine(target, blender.Portable!.Executable);
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllBytes(executable, []);
        var connection = Assert.Single(core.Connections.Build(new Dictionary<string, string>()), item => item.Id == blender.Id);
        Assert.Equal(Trex.Core.Connections.ConnectionState.InstalledNotConnected, connection.State);
        Assert.Equal("Manage production tool", Assert.Single(connection.Actions).Label);
    }

    [Fact]
    public async Task A_discovered_but_unusable_Blender_is_neither_registered_nor_downloaded_again()
    {
        using var box = new Sandbox("existing-production");
        if (!OperatingSystem.IsWindows() || box.Platform.Architecture != "x64") return;
        using var previous = new Sandbox("previous-production");
        var core = box.Core();
        var blender = Trex.Core.Connections.ProductionTools.FindDefinition("blender")!;
        var executable = Path.Combine(previous.Home, "runtimes", "production", blender.Id, blender.Portable!.Executable);
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllBytes(executable, []);
        var local = new Trex.Core.Connections.ProductionTools(box.Platform, core.Downloads, previous.Home);

        var check = await local.UseExistingAsync(blender.Id, executable, CancellationToken.None);
        Assert.False(check.Succeeded);
        Assert.False(File.Exists(Path.Combine(box.Home, "runtimes", "production", "blender.location.json")));

        // A current-profile install has deterministic precedence over other machine installations.
        var managed = Path.Combine(box.Home, "runtimes", "production", blender.Id, blender.Portable.Executable);
        Directory.CreateDirectory(Path.GetDirectoryName(managed)!);
        File.WriteAllBytes(managed, []);
        await Assert.ThrowsAsync<Trex.Core.Connections.InstallFailedException>(
            () => local.InstallAsync(blender.Id, CancellationToken.None));
        Assert.Empty(core.Downloads.GetAll());
        Assert.True(File.Exists(managed));
        Assert.True(File.Exists(executable));
    }

    [Fact]
    public void House_completion_requires_a_saved_3d_file()
    {
        using var box = new Sandbox("house-output");
        const string request = "Create a 3D home with two floors, a garden, a pool, and a car.";
        var path = Path.Combine(box.Project, "house.obj");
        var session = new Trex.Core.Sessions.Session { Project = box.Project,
            Artifacts = [new() { Kind = Trex.Core.Sessions.ArtifactKind.File, Name = "house.obj", Path = path }] };
        Assert.False(Trex.Core.Orchestration.RequestedOutcomeValidator.Validate(session, Trex.Core.Orchestration.RequestKind.Build, request).Success);
        File.WriteAllText(path, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
        Assert.True(Trex.Core.Orchestration.RequestedOutcomeValidator.Validate(session, Trex.Core.Orchestration.RequestKind.Build, request).Success);
    }

    [Fact]
    public void Obj_preview_triangulates_faces_and_resolves_negative_indices()
    {
        using var box = new Sandbox();
        var path = Path.Combine(box.Project, "quad.obj");
        File.WriteAllText(path, "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf -4/1 -3/2 -2/3 -1/4 # quad\n");
        Assert.Equal(2, StlMesh.ReadObj(path, default).TriangleCount);
        File.AppendAllText(path, "f 1 2 99\n");
        Assert.Throws<InvalidDataException>(() => StlMesh.ReadObj(path, default));
    }

    [Fact]
    public void Embedded_gltf_preview_reads_real_vertices_and_rejects_external_buffers()
    {
        using var box = new Sandbox();
        var path = Path.Combine(box.Project, "triangle.gltf");
        var bytes = new byte[36];
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(12), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(28), 1);
        var address = "data:application/octet-stream;base64," + Convert.ToBase64String(bytes);
        var gltf = $$$"""
            {
              "asset":{"version":"2.0"},
              "buffers":[{"byteLength":36,"uri":"{{{address}}}"}],
              "bufferViews":[{"buffer":0,"byteLength":36}],
              "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"}],
              "meshes":[{"primitives":[{"attributes":{"POSITION":0}}]}],
              "nodes":[{"mesh":0}],"scenes":[{"nodes":[0]}]
            }
            """;
        File.WriteAllText(path, gltf);
        Assert.True(Assert.Single(StlMesh.ReadGltf(path, default).Preview).B.X > 0);
        File.WriteAllText(path, gltf.Replace(address, "../external.bin", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => StlMesh.ReadGltf(path, default));
    }

    [Fact]
    public void Stl_preview_loads_real_triangles_and_rejects_nonfinite_vertices()
    {
        using var box = new Sandbox();
        var path = Path.Combine(box.Project, "sample.stl");
        var text = "solid sample\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 12 0 0\nvertex 0 7 0\nendloop\nendfacet\nendsolid sample\n";
        File.WriteAllText(path, text);
        var mesh = StlMesh.Read(path, CancellationToken.None);
        Assert.Equal(1, mesh.TriangleCount);
        Assert.True(Assert.Single(mesh.Preview).B.X > 0);
        File.WriteAllText(path, text.Replace("vertex 12", "vertex NaN", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => StlMesh.Read(path, CancellationToken.None));
    }
}
