using System.Net;
using Trex.Core.Agents;
using Trex.Core.Attachments;

namespace Trex.Tests;

public sealed class TrexAttachmentDispatchTests
{
    [Fact]
    public async Task Four_images_keep_order_identity_and_dimensions_through_codex_dispatch()
    {
        using var box = new Sandbox("four-image-dispatch"); var core = box.Core();
        var sources = Enumerable.Range(1, 4).Select(index => Path.Combine(box.Root, $"zone-{index}.png")).ToArray();
        foreach (var path in sources) File.WriteAllBytes(path, PngHeader(640, 480));
        var (attached, refused) = await core.Attachments.PrepareAsync(Path.Combine(box.Home, "attachments", "four"), sources, false, CancellationToken.None);
        Assert.Empty(refused); Assert.Equal(4, attached.Count);
        Assert.Equal(sources.Select(path => Path.GetFileNameWithoutExtension(path)), attached.Select(item => Path.GetFileNameWithoutExtension(item.Name)));
        Assert.All(attached, item => { Assert.Equal(640, item.Width); Assert.Equal(480, item.Height); Assert.True(File.Exists(item.Path)); });
        var codex = core.Registry.Get("codex")!;
        var delivered = AttachmentService.ForAdapter(attached, codex, true);
        Assert.Equal(4, delivered.Count);
        var args = CodexAdapter.BuildArguments(new AgentInvocation { Prompt = "Combine four site zones", WorkingDirectory = box.Project, Attachments = delivered }, Path.Combine(box.Root, "message.txt"));
        Assert.Equal(4, args.Select((value, index) => value == "-i" ? args[index + 1] : null).Where(value => value is not null).Count());
        Assert.Equal(attached.Select(item => item.Path), args.Zip(args.Skip(1)).Where(pair => pair.First == "-i").Select(pair => pair.Second));
    }

    [Fact]
    public async Task Four_images_reach_opencode_as_ordered_file_arguments_without_a_private_server()
    {
        // Live OpenCode 2.0.10: --standalone hides the user's configured providers, and repeated --file attaches every image.
        using var box = new Sandbox("four-image-opencode"); var core = box.Core();
        var sources = Enumerable.Range(1, 4).Select(index => Path.Combine(box.Root, $"zone-{index}.png")).ToArray();
        foreach (var path in sources) File.WriteAllBytes(path, PngHeader(800, 600));
        var (attached, refused) = await core.Attachments.PrepareAsync(Path.Combine(box.Home, "attachments", "oc"), sources, false, CancellationToken.None);
        Assert.Empty(refused);
        var adapter = core.Registry.Get("opencode")!;
        var delivered = AttachmentService.ForAdapter(attached, adapter, null);
        Assert.Equal(4, delivered.Count);
        foreach (var v2 in new[] { false, true })
        {
            var args = OpenCodeAdapter.BuildArguments(new AgentInvocation { Prompt = "Combine four zones", WorkingDirectory = box.Project, Attachments = delivered }, v2);
            Assert.DoesNotContain("--standalone", args);
            Assert.Equal(attached.Select(item => item.Path), args.Zip(args.Skip(1)).Where(pair => pair.First == "--file").Select(pair => pair.Second));
        }
        // A model that reports no image input receives none of them.
        Assert.Empty(AttachmentService.ForAdapter(attached, adapter, false));
    }

    [Fact]
    public void Four_images_are_listed_in_order_for_agents_that_view_files_with_their_own_tool()
    {
        using var box = new Sandbox("four-image-readtool"); var core = box.Core();
        var images = Enumerable.Range(1, 4).Select(index => new Attachment { Path = Path.Combine(box.Root, $"zone-{index}.png"), Name = $"zone-{index}.png", Kind = AttachmentKind.Image, Width = 640, Height = 480 }).ToArray();
        foreach (var id in new[] { "antigravity", "claude-code", "gemini-cli" })
        {
            var delivered = AttachmentService.ForAdapter(images, core.Registry.Get(id)!, null);
            Assert.Equal(4, delivered.Count);
            var prompt = AttachmentService.PromptSection(delivered, true);
            var positions = images.Select(image => prompt.IndexOf(image.Path, StringComparison.Ordinal)).ToArray();
            Assert.All(positions, position => Assert.True(position >= 0, id));
            Assert.Equal(positions.Order(), positions);
            Assert.Contains("Inspect every attached image as image content", prompt);
        }
    }

    [Fact]
    public void Claude_code_image_contract_exposes_every_image_folder_to_its_read_tool()
    {
        // CONTRACT TEST ONLY. Claude Code 2.0.14 is installed but not signed in, so no real provider run exists.
        // The contract: images are not attached as a flag; each image's folder is added to the workspace so the Read tool can open the pixels.
        using var box = new Sandbox("claude-image-contract");
        var folders = new[] { Path.Combine(box.Root, "a"), Path.Combine(box.Root, "b") };
        var images = new List<Attachment>();
        for (var index = 0; index < 4; index++)
        {
            var folder = folders[index % 2]; Directory.CreateDirectory(folder);
            images.Add(new Attachment { Path = Path.Combine(folder, $"zone-{index + 1}.png"), Name = $"zone-{index + 1}.png", Kind = AttachmentKind.Image });
        }
        var args = ClaudeCodeAdapter.BuildArguments(new AgentInvocation { Prompt = "Combine the zones", WorkingDirectory = box.Project, Attachments = images });
        var added = args.Zip(args.Skip(1)).Where(pair => pair.First == "--add-dir").Select(pair => pair.Second).ToArray();
        Assert.All(folders, folder => Assert.Contains(folder, added, StringComparer.OrdinalIgnoreCase));
        Assert.Equal(ImageTransportKind.WorkspaceReadTool, box.Core().Registry.Get("claude-code")!.ImageTransport);
        var prompt = AttachmentService.PromptSection(images, true);
        var positions = images.Select(image => prompt.IndexOf(image.Path, StringComparison.Ordinal)).ToArray();
        Assert.All(positions, position => Assert.True(position >= 0));
        Assert.Equal(positions.Order(), positions);
    }

    [Fact]
    public void Provider_rejecting_the_client_is_not_reported_as_a_sign_in_problem()
    {
        // Gemini CLI 0.61.0 with a signed-in free account: exit 55, IneligibleTierError.
        Assert.True(CliAgentAdapter.IsUnsupportedClientFailure("Error authenticating: IneligibleTierError: This client is no longer supported for Gemini Code Assist for individuals."));
        Assert.False(CliAgentAdapter.IsUnsupportedClientFailure("Please sign in to continue"));
    }

    [Fact]
    public async Task Invalid_image_is_refused_and_never_becomes_provider_input()
    {
        using var box = new Sandbox("bad-image"); var core = box.Core();
        var path = Path.Combine(box.Root, "broken.png"); File.WriteAllBytes(path, [1, 2, 3, 4]);
        var (attached, refused) = await core.Attachments.PrepareAsync(Path.Combine(box.Home, "attachments", "bad"), [path], false, CancellationToken.None);
        Assert.Empty(attached); Assert.Contains("invalid or unsupported", Assert.Single(refused));
        Assert.Empty(Directory.GetFiles(Path.Combine(box.Home, "attachments", "bad")));
    }

    private static byte[] PngHeader(int width, int height)
    {
        var bytes = new byte[24];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(bytes, 0);
        bytes[11] = 13; "IHDR"u8.CopyTo(bytes.AsSpan(12));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        return bytes;
    }

    [Fact]
    public void Design_image_reaches_native_codex_transport_but_not_text_only_adapter()
    {
        using var box = new Sandbox("design-dispatch"); var core = box.Core();
        var image = new Attachment { Path = Path.Combine(box.Root,"design.png"), Name = "design.png", Kind = AttachmentKind.Image };
        var codex = core.Registry.Get("codex")!; var hermes = core.Registry.Get("hermes")!;
        Assert.Equal(ImageTransportKind.NativeImageFlag, codex.ImageTransport);
        Assert.True(codex.ModelSettings.SupportsVision);
        var supported = AttachmentService.ForAdapter([image], codex, true);
        Assert.Single(supported);
        var arguments = CodexAdapter.BuildArguments(new AgentInvocation { Prompt = "Review supplied design image", WorkingDirectory = box.Project, Attachments = supported }, Path.Combine(box.Root,"last-message.txt"));
        Assert.Contains("-i", arguments); Assert.Contains(image.Path, arguments);
        var incompatible = AttachmentService.ForAdapter([image], hermes, false);
        Assert.Empty(incompatible);
        Assert.Empty(AttachmentService.PromptSection(incompatible, false));
        Assert.Contains("not sent", AttachmentService.Plan([image], [(hermes,null,false)])[0].Lines.Single());
    }

    [Fact]
    public void Opencode_requires_transport_and_respects_model_vision_metadata()
    {
        using var box = new Sandbox("image-compatibility"); var adapter = box.Core().Registry.Get("opencode")!;
        var image = new Attachment { Path = "design.png", Name = "design.png", Kind = AttachmentKind.Image };
        Assert.Empty(AttachmentService.ForAdapter([image],adapter,false));
        Assert.Single(AttachmentService.ForAdapter([image],adapter,true));
        Assert.Single(AttachmentService.ForAdapter([image],adapter,null));
        Assert.Contains("model image support is unverified", AttachmentService.Plan([image], [(adapter,"provider/model",null)])[0].Lines.Single());
        Assert.Contains("reported as image-incompatible", AttachmentService.Plan([image], [(adapter,"provider/model",false)])[0].Lines.Single());
    }

    [Fact]
    public void Cli_provider_image_transports_survive_interface_dispatch()
    {
        using var box = new Sandbox("provider-image-transports"); var core = box.Core();
        var expected = new Dictionary<string, ImageTransportKind>
        {
            ["codex"] = ImageTransportKind.NativeImageFlag,
            ["claude-code"] = ImageTransportKind.WorkspaceReadTool,
            ["gemini-cli"] = ImageTransportKind.WorkspaceReadTool,
            ["opencode"] = ImageTransportKind.FileArgument,
            ["ollama"] = ImageTransportKind.HttpImagePayload,
        };
        foreach (var (id, transport) in expected)
        {
            var adapter = core.Registry.Get(id)!;
            Assert.Equal(transport, adapter.ImageTransport);
            Assert.True(AttachmentService.ImageInput(adapter, null) == ImageInputStatus.Unverified, id);
            Assert.Equal(ImageInputStatus.Unsupported, AttachmentService.ImageInput(adapter, false));
        }
        var antigravity = core.Registry.Get("antigravity")!;
        // Verified live with agy 1.5.13 print mode: it views images through its workspace file tool (no native image flag).
        Assert.Equal(ImageTransportKind.WorkspaceReadTool, antigravity.ImageTransport);
        Assert.Equal(ImageInputStatus.Unverified, AttachmentService.ImageInput(antigravity, null));
        Assert.Equal(ImageInputStatus.Unsupported, AttachmentService.ImageInput(antigravity, false));
    }

    [Fact]
    public void Text_only_adapter_receives_only_office_text_not_original_container()
    {
        using var box = new Sandbox("office-dispatch"); var adapter = box.Core().Registry.Get("hermes")!;
        var text = Path.Combine(box.Root,"report.docx.txt"); File.WriteAllText(text,"Useful report text");
        var original = new Attachment { Path = Path.Combine(box.Root,"report.docx"), Name = "report.docx", Kind = AttachmentKind.Office, ExtractedTextPath = text };
        var supplied = Assert.Single(AttachmentService.ForAdapter([original],adapter,false));
        Assert.Equal(AttachmentKind.Text,supplied.Kind); Assert.Equal(text,supplied.Path);
        var prompt = AttachmentService.PromptSection([supplied],false);
        Assert.Contains("Useful report text",prompt); Assert.DoesNotContain(original.Path,prompt);
    }

    [Theory]
    [InlineData(429,"{\"error\":{\"code\":\"insufficient_quota\"}}", AgentAvailabilityState.UsageExhausted)]
    [InlineData(429,"{\"error\":{\"code\":\"rate_limit_exceeded\"}}", AgentAvailabilityState.RateLimited)]
    [InlineData(403,"{}", AgentAvailabilityState.AuthenticationRequired)]
    [InlineData(400,"{\"message\":\"quota exhausted\"}", AgentAvailabilityState.Unknown)]
    public async Task Http_health_uses_structured_status_and_codes_only(int status,string body,AgentAvailabilityState expected)
    {
        using var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
        var failure = await ProviderHttpFailure.ReadAsync(response,CancellationToken.None);
        Assert.Equal(expected,failure.State);
        Assert.Null(failure.RetryAfter);
    }
}
