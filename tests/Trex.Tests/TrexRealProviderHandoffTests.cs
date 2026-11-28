using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using Trex.Core.Agents;
using Trex.Core.Orchestration;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Sessions;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Opt-in live-provider exercise. Uses only catalogued zero-cost OpenCode Zen
/// models, runs through the real OpenCode adapter and T-Rex RequestEngine, and
/// keeps all artifacts under the ignored .tmp/trex-rc folder.
/// </summary>
public sealed class TrexRealProviderHandoffTests
{
    private const string OptInVariable = "TREX_REAL_FREE_PROVIDER_TESTS";
    private const string FreeCostHint = "Free (OpenCode Zen)";

    [Fact]
    [Trait("Category", "RealProvider")]
    public async Task Free_models_produce_and_review_a_verified_artifact_in_a_continued_conversation()
    {
        if (Environment.GetEnvironmentVariable(OptInVariable) != "1") return;
        // The caller must explicitly bind auxiliary title/summary work to a free model too.
        using var config = JsonDocument.Parse(Environment.GetEnvironmentVariable("OPENCODE_CONFIG_CONTENT") ?? "{}");
        Assert.Equal("opencode/beam-free", config.RootElement.GetProperty("small_model").GetString());
        var project = Path.Combine(FindRepositoryRoot(), ".tmp", "trex-intelligent-evidence", "live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        var platform = PlatformFactory.Create(project);
        var adapter = new OpenCodeAdapter(new ProcessRunner(platform), platform);
        var detection = adapter.Detect(platform);
        Assert.Equal(AgentStatus.Available, detection.Status);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var discovery = await adapter.GetModelsAsync(detection, timeout.Token);
        if (discovery.Status != ModelDiscoveryStatus.Ok)
            await File.WriteAllTextAsync(Path.Combine(project, "report.json"), JsonSerializer.Serialize(new
            {
                outcome = "blocked_before_inference", stage = "model_discovery", discovery.Status, discovery.Message, discovery.Source,
                model_calls = 0, paid_calls = 0,
            }, new JsonSerializerOptions { WriteIndented = true }), timeout.Token);
        Assert.Equal(ModelDiscoveryStatus.Ok, discovery.Status);
        foreach (var model in new[] { "opencode/beam-free", "opencode/deepseek-v4.1-flash-free" })
            Assert.Contains(discovery.Models, entry => entry.Id == model && entry.CostHint == FreeCostHint);
        var marker = "TREX_HANDOFF_" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        var store = new SessionStore(platform.Paths.Sessions);
        var author = await Run("opencode/beam-free",
            "Create an SVG icon, not a photograph: one blue circle on a white 160 by 100 canvas. " +
            "Set the root svg id to " + marker + ". Use only svg, rect and circle with flat fills; no other elements or attributes except id, width, height, viewBox, x, y, cx, cy, r, fill. No tools or commands.",
            ChatMode.Build, "");
        var artifact = Assert.Single(author.Artifacts, item => item.MediaType == "image/svg+xml");
        Assert.Contains(marker, await File.ReadAllTextAsync(artifact.Path, timeout.Token));
        var png = Assert.Single(author.Artifacts, item => item.MediaType == "image/png");
        Assert.True(RequestedOutcomeValidator.Validate(author, RequestKind.Build, "Generate a PNG image").Success);
        var relative = Path.GetRelativePath(project, artifact.Path).Replace('\\', '/');
        var reviewer = await Run("opencode/deepseek-v4.1-flash-free",
            "Use your native read tool to inspect " + relative + " in this workspace. Report the exact root svg id in one line MARKER: value. " +
            "Report the supplied artifact identity in one line SHA256: " + artifact.Sha256.ToLowerInvariant() + ". Do not create, modify or render files. Do not run commands or contact other services.",
            ChatMode.Ask, author.Id);
        var reply = Assert.Single(reviewer.Messages, item => item.Type == MessageType.Result).Text;
        Assert.Contains(marker, reply);
        Assert.Contains(artifact.Sha256, reply, StringComparison.OrdinalIgnoreCase);
        var reads = reviewer.Events.Where(item => item.Source == RuntimeEventSource.Provider && item.Kind == RuntimeEventKind.ToolStarted
            && item.Title.StartsWith("read:", StringComparison.OrdinalIgnoreCase) && item.Title.Contains(Path.GetFileName(artifact.Path))).ToArray();
        Assert.NotEmpty(reads);
        Assert.Equal(author.Id, store.Load(reviewer.Id)!.ContinuedFrom);
        await File.WriteAllTextAsync(Path.Combine(project, "report.json"), JsonSerializer.Serialize(new
        {
            outcome = "verified",
            scope = "real OpenCode adapter, same provider, two free models, two continued T-Rex turns; not independent providers or neural raster generation",
            author_session = author.Id, reviewer_session = reviewer.Id,
            author_model = "opencode/beam-free", reviewer_model = "opencode/deepseek-v4.1-flash-free",
            artifact = artifact.Path, artifact.Sha256, png = png.Path, png_sha256 = png.Sha256,
            provider_read_events = reads.Length,
            author_calls = author.Runs.Count, reviewer_calls = reviewer.Runs.Count,
            author_usage = author.Usage, reviewer_usage = reviewer.Usage,
        }, new JsonSerializerOptions { WriteIndented = true }), timeout.Token);

        async Task<Session> Run(string model, string request, ChatMode mode, string prior)
        {
            var member = new TeamMember(adapter, model, null, false, PrivacyKind.Cloud);
            var options = new RequestOptions
            {
                Project = project, StorageRoot = project, Request = request, Members = [member], Leader = member,
                ChosenMode = mode, Intent = RequestClassifier.Classify(request, mode, project, false), ContinuedFrom = prior,
                ProjectWritesAllowed = mode == ChatMode.Build, AskBeforeWrites = false, AllowCommands = false,
                Permissions = new() { ReadFiles = true, WriteProject = mode == ChatMode.Build, RunCommands = false, Network = true },
                Budget = new() { MaximumInvocations = 2, MaximumElapsed = TimeSpan.FromMinutes(2) },
            };
            var session = await new RequestEngine(options, new AgentRegistry(platform, [adapter]), new DenyWritesHost(), store).RunAsync(timeout.Token);
            Assert.True(session.Status == SessionStatus.Complete, session.Outcome?.Reason);
            return session;
        }
    }

    [Fact]
    [Trait("Category", "RealProvider")]
    public async Task OpenCode_Zen_free_models_exchange_bounded_svg_through_Trex_requests()
    {
        if (Environment.GetEnvironmentVariable(OptInVariable) != "1") return;

        var repository = FindRepositoryRoot();
        var project = Path.Combine(repository, ".tmp", "trex-rc", "real-provider-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);

        var platform = PlatformFactory.Create(project);
        var adapter = new OpenCodeAdapter(new ProcessRunner(platform), platform);
        var detection = adapter.Detect(platform);
        Assert.NotNull(detection.Path);
        Assert.Equal(AgentStatus.Available, detection.Status);

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var discovery = await adapter.GetModelsAsync(detection, timeout.Token);
        var catalog = discovery.Models;
        if (discovery.Status != ModelDiscoveryStatus.Ok)
        {
            // Capture the exact read-only CLI inventory T-Rex is expected to parse;
            // this is diagnostic evidence only and never falls back to paid models.
            var direct = await new ProcessRunner(platform).RunAsync(new ProcessRequest
            {
                FileName = detection.Path,
                Arguments = ["models"],
                WorkingDirectory = project,
                Timeout = TimeSpan.FromSeconds(60),
                Label = "OpenCode model inventory diagnostic",
            }, timeout.Token);
            catalog = direct.Succeeded ? OpenCodeAdapter.ParseModels(direct.Stdout) : [];
            Assert.True(catalog.Count > 0, $"OpenCode model inventory was empty through both adapter and diagnostic runner ({discovery.Status}; {discovery.Source}).");
        }
        var freeModels = catalog.Where(model => model.CostHint == FreeCostHint)
            .OrderBy(model => model.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        var modelSelection = "T-Rex OpenCode adapter catalog";
        Assert.True(freeModels.Length >= 2, "OpenCode did not report two zero-cost Zen models.");

        // Two distinct models under one provider. T-Rex assigns each run its
        // selected model; the harness explicitly passes the first artifact on.
        var author = freeModels[0];
        var reviewer = freeModels[1];
        var marker = "TREX_HANDOFF_" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        var sourcePrompt = "Return one compact, valid SVG document only. Draw a blue circle on a white 160 by 100 canvas. Add role=img, a short accessible title, and a desc element whose exact text is " + marker + ". Do not use tools, commands, external references, scripts, or explanations.";
        var sourceRun = await RunTrexQuestionAsync(platform, adapter, project, author.Id, sourcePrompt, timeout.Token);
        Trex.Core.Json.WriteFile(Path.Combine(project, "author-session.json"), sourceRun.Session);
        var sourceReply = sourceRun.Reply;
        var sourceSvg = ExtractAndValidateSvg(sourceReply);
        Assert.Contains(marker, sourceSvg, StringComparison.Ordinal);
        var sourcePath = Path.Combine(project, "artifact.svg");
        await File.WriteAllTextAsync(sourcePath, sourceSvg, new UTF8Encoding(false), timeout.Token);
        var sourceHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(sourcePath, timeout.Token))).ToLowerInvariant();

        var reviewerPrompt = "Use your native read tool to read artifact.svg from the current workspace before answering; do not rely on SVG contents supplied in this prompt. First return the exact unique desc marker you read as `MARKER: <value>`. Confirm the supplied SHA-256 by returning the next line exactly `SHA256: <lowercase 64-character digest>`. Then return a refined valid SVG after a line exactly `SVG:`. Keep the same blue-circle design, preserve role=img, title, and desc marker, and add a visible dark outline. Do not write files, run commands, access the network, or explain.\n"
            + "Expected SHA-256: " + sourceHash;
        var reviewRun = await RunTrexQuestionAsync(platform, adapter, project, reviewer.Id, reviewerPrompt, timeout.Token, projectless: false);
        Trex.Core.Json.WriteFile(Path.Combine(project, "reviewer-session.json"), reviewRun.Session);
        var reviewReply = reviewRun.Reply;
        var markerMatch = Regex.Match(reviewReply, @"(?im)^MARKER:\s*([A-Z0-9_]+)\s*$");
        Assert.True(markerMatch.Success, "Reviewer did not echo the synthetic marker read from artifact.svg.");
        Assert.Equal(marker, markerMatch.Groups[1].Value);
        var readEvents = reviewRun.Session.Events.Where(item => item.Source == RuntimeEventSource.Provider
            && item.Kind == RuntimeEventKind.ToolStarted
            && item.Title.StartsWith("read:", StringComparison.OrdinalIgnoreCase)
            && item.Title.Contains("artifact.svg", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.NotEmpty(readEvents);
        var hashMatch = Regex.Match(reviewReply, @"(?im)^SHA256:\s*([0-9a-f]{64})\s*$");
        Assert.True(hashMatch.Success, "Reviewer did not report the artifact hash.");
        Assert.Equal(sourceHash, hashMatch.Groups[1].Value.ToLowerInvariant());
        var refinedSvg = ExtractAndValidateSvg(reviewReply[(hashMatch.Index + hashMatch.Length)..]);
        var refinedPath = Path.Combine(project, "artifact.refined.svg");
        await File.WriteAllTextAsync(refinedPath, refinedSvg, new UTF8Encoding(false), timeout.Token);
        var refinedHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(refinedPath, timeout.Token))).ToLowerInvariant();

        var report = new
        {
            outcome = "complete",
            provider = "OpenCode Zen",
            handoff = "two sequential T-Rex RequestEngine sessions; same provider, two free models; not an independent-provider handoff",
            author_model = author.Id,
            reviewer_model = reviewer.Id,
            model_selection = modelSelection,
            source_sha256 = sourceHash,
            reviewer_reported_sha256 = hashMatch.Groups[1].Value.ToLowerInvariant(),
            reviewer_reported_marker = markerMatch.Groups[1].Value,
            refined_sha256 = refinedHash,
            reviewer_native_read_tool_event_count = readEvents.Length,
            reviewer_native_read_tool = "read",
            reviewer_native_read_target = "artifact.svg",
            artifacts = new[] { "artifact.svg", "artifact.refined.svg" },
        };
        await File.WriteAllTextAsync(Path.Combine(project, "report.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false), timeout.Token);
    }

    private static async Task<(string Reply, Session Session)> RunTrexQuestionAsync(IPlatformService platform, IAgentAdapter adapter, string project, string model, string request, CancellationToken token, bool projectless = true)
    {
        var member = new TeamMember(adapter, model, null, false, PrivacyKind.Cloud);
        var registry = new AgentRegistry(platform, [adapter]);
        var options = new RequestOptions
        {
            Project = project,
            Projectless = projectless,
            StorageRoot = project,
            Request = request,
            Members = [member],
            Leader = member,
            Team = "real-provider-opt-in",
            AskBeforeWrites = true,
            ProjectWritesAllowed = false,
            AllowCommands = false,
            Intent = new RequestIntent(RequestKind.Question, NeededCapability.None, "Bounded synthetic provider handoff")
        };
        var session = await new RequestEngine(options, registry, new DenyWritesHost()).RunAsync(token);
        Assert.Equal(SessionStatus.Complete, session.Status);
        return (Assert.Single(session.Messages, message => message.Type == MessageType.Result).Text, session);
    }

    private static string ExtractAndValidateSvg(string reply)
    {
        var match = Regex.Match(reply, @"<svg\b[\s\S]*?</svg>", RegexOptions.IgnoreCase);
        Assert.True(match.Success, "Provider returned no complete SVG document.");
        Assert.InRange(match.Value.Length, 1, 16_384);
        Assert.DoesNotMatch(match.Value, @"(?is)<(script|foreignObject|iframe|image)\b|\bon[a-z]+\s*=|(?:href|src)\s*=|javascript:");
        using var text = new StringReader(match.Value);
        using var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16_384 });
        reader.MoveToContent();
        Assert.Equal("svg", reader.LocalName);
        return match.Value;
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("Could not locate Trex.slnx for the isolated provider report.");
    }

    private sealed class DenyWritesHost : IEngineHost
    {
        public Task<ApprovalDecision> RequestApprovalAsync(ApprovalRequest request, CancellationToken cancellationToken) => Task.FromResult(ApprovalDecision.Deny);
        public Task<string?> AskUserAsync(PendingQuestion question, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }
}
