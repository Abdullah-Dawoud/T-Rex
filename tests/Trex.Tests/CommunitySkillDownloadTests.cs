using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Trex.Core.Downloads;
using Trex.Core.Skills;

namespace Trex.Tests;

public sealed class CommunitySkillDownloadTests
{
    [Theory]
    [InlineData("https://github.com/example/skills/tree/main/demo?tab=readme#instructions")]
    [InlineData("https://github.com/example/skills/tree/%6dain/demo/")]
    public async Task Browser_folder_links_normalize_query_fragment_and_encoded_reference(string url)
    {
        using var sandbox = new Sandbox("community-url");
        var content = "---\nname: Fixture Skill\ndescription: Imported fixture\n---\nInstructions.\n"u8.ToArray();
        var blob = Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes($"blob {content.Length}\0").Concat(content).ToArray())).ToLowerInvariant();
        using var http = new HttpClient(new GitHubHandler(content, blob));
        var manager = new SkillManager(sandbox.Platform, downloads: http);
        var installed = await manager.AddFromGitHubAsync(url, null, default);
        Assert.Equal("demo", installed.Manifest.Source!.BasePath);
        Assert.True(File.Exists(Path.Combine(installed.Folder, "SKILL.md")));
    }

    [Theory]
    [InlineData("release/v2")]
    [InlineData("release%2Fv2")]
    public async Task Branch_names_with_slashes_resolve_before_selecting_skill_folder(string reference)
    {
        using var sandbox = new Sandbox("community-branch");
        var content = "---\nname: Fixture Skill\ndescription: Imported fixture\n---\nInstructions.\n"u8.ToArray();
        var blob = Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes($"blob {content.Length}\0").Concat(content).ToArray())).ToLowerInvariant();
        using var http = new HttpClient(new GitHubHandler(content, blob, branch: "release/v2"));
        var installed = await new SkillManager(sandbox.Platform, downloads: http)
            .AddFromGitHubAsync("https://github.com/example/skills/tree/" + reference + "/demo", null, default);
        Assert.Equal("demo", installed.Manifest.Source!.BasePath);
    }

    [Fact]
    public async Task Metadata_timeout_reports_failed_with_retry_guidance_instead_of_user_cancellation()
    {
        using var sandbox = new Sandbox("community-skill-metadata-timeout");
        using var http = new HttpClient(new TimedOutMetadata());
        var downloads = new DownloadManager(sandbox.Platform.Paths.DataRoot, http, [sandbox.Platform.Paths.CacheRoot]);
        var manager = new SkillManager(sandbox.Platform, downloads: http, downloadManager: downloads);
        await Assert.ThrowsAsync<SkillException>(() => manager.AddFromGitHubAsync("https://github.com/example/skills/tree/main/demo", null, default));
        var entry = Assert.Single(downloads.GetAll());
        Assert.Equal(DownloadState.Failed, entry.State);
        Assert.Contains("timed out", entry.Error);
        Assert.Contains("retry", entry.Error);
    }

    private sealed class TimedOutMetadata : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromException<HttpResponseMessage>(new TaskCanceledException("HTTP metadata deadline exceeded."));
    }

    [Fact]
    public async Task GitHub_folder_import_tracks_metadata_and_files_and_replaces_corrupt_cache()
    {
        using var sandbox = new Sandbox("community-skill-download");
        var content = "---\nname: Fixture Skill\ndescription: Imported fixture\n---\nInstructions.\n"u8.ToArray();
        var blob = Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes($"blob {content.Length}\0").Concat(content).ToArray())).ToLowerInvariant();
        var handler = new GitHubHandler(content, blob);
        using var http = new HttpClient(handler);
        var downloads = new DownloadManager(sandbox.Platform.Paths.DataRoot, http, [sandbox.Platform.Paths.CacheRoot]);
        var manager = new SkillManager(sandbox.Platform, downloads: http, downloadManager: downloads);

        var installed = await manager.AddFromGitHubAsync("https://github.com/example/skills/tree/main/demo", null, default);
        Assert.Equal("Fixture Skill", installed.Manifest.Name);
        var transfer = Assert.Single(downloads.GetAll(), item => item.Id == "skill-file-" + blob);
        var parent = Assert.Single(downloads.GetAll(), item => item.Id.StartsWith("skill-import-", StringComparison.Ordinal));
        Assert.Equal(DownloadState.Ready, transfer.State);
        Assert.Equal(parent.Group?.Id, transfer.Group?.Id);
        Assert.Equal("Fixture Skill", transfer.Group?.Title);
        Assert.True(transfer.ProtectedByInstall);
        Assert.Equal(content.Length, transfer.ExpectedBytes);
        Assert.Equal("Community skill file", transfer.Purpose);
        Assert.Equal("Unverified", transfer.Integrity); // Git blob SHA-1 is checked by importer, not misreported as SHA-256.
        Assert.Equal(DownloadState.Installed, parent.State);
        Assert.Equal(1, handler.RawRequests);

        File.WriteAllText(transfer.Destination, "corrupt");
        await manager.AddFromGitHubAsync("https://github.com/example/skills/tree/main/demo", null, default);
        Assert.Equal(content, await File.ReadAllBytesAsync(transfer.Destination));
        Assert.Equal(2, handler.RawRequests);
    }

    [Fact]
    public async Task Cancelling_import_cancels_a_pending_metadata_request_and_updates_inventory()
    {
        using var sandbox = new Sandbox("community-skill-metadata-cancel");
        var handler = new GitHubHandler([], "", blockMetadata: true);
        using var http = new HttpClient(handler);
        var downloads = new DownloadManager(sandbox.Platform.Paths.DataRoot, http, [sandbox.Platform.Paths.CacheRoot]);
        var manager = new SkillManager(sandbox.Platform, downloads: http, downloadManager: downloads);

        var import = manager.AddFromGitHubAsync("https://github.com/example/skills/tree/main/demo", null, default);
        await handler.MetadataStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var entry = Assert.Single(downloads.GetAll(), item => item.Id.StartsWith("skill-import-", StringComparison.Ordinal));
        Assert.True(downloads.Cancel(entry.Id));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => import);
        Assert.Equal(DownloadState.Cancelled, Assert.Single(downloads.GetAll(), item => item.Id == entry.Id).State);
    }

    [Fact]
    public async Task GitHub_folder_import_rejects_malformed_blob_hash_before_creating_outside_cache_path()
    {
        using var sandbox = new Sandbox("community-skill-invalid-blob");
        var content = "---\nname: Fixture Skill\ndescription: Imported fixture\n---\nInstructions.\n"u8.ToArray();
        var traversal = string.Join(Path.DirectorySeparatorChar.ToString(), ["..", "..", "..", "outside", "escaped.bin"]);
        var handler = new GitHubHandler(content, traversal);
        using var http = new HttpClient(handler);
        var manager = new SkillManager(sandbox.Platform, downloads: http);
        var escapedDirectory = Path.Combine(sandbox.Platform.Paths.DataRoot, "outside");

        await Assert.ThrowsAsync<SkillException>(() => manager.AddFromGitHubAsync("https://github.com/example/skills/tree/main/demo", null, default));

        Assert.False(Directory.Exists(escapedDirectory));
        Assert.Equal(0, handler.RawRequests);
    }

    private sealed class Capture(Trex.Core.Installs.InstallChoice choice) : Trex.Core.Installs.IInstallPrompt
    {
        public List<Trex.Core.Installs.InstallDialogModel> Shown { get; } = [];
        public Task<Trex.Core.Installs.InstallChoice> AskAsync(Trex.Core.Installs.InstallDialogModel model, CancellationToken cancellationToken) { Shown.Add(model); return Task.FromResult(choice); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_external_GitHub_skill_shows_the_link_commit_and_hash_before_anything_is_installed(bool allow)
    {
        using var sandbox = new Sandbox("github-install-dialog");
        var content = "---\nname: Fixture Skill\ndescription: Imported fixture\n---\nInstructions.\n"u8.ToArray();
        var blob = Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes($"blob {content.Length}\0").Concat(content).ToArray())).ToLowerInvariant();
        using var http = new HttpClient(new GitHubHandler(content, blob));
        var manager = new SkillManager(sandbox.Platform, downloads: http);
        var prompt = new Capture(allow ? Trex.Core.Installs.InstallChoice.Allow : Trex.Core.Installs.InstallChoice.Deny);
        var pipeline = new Trex.Core.Installs.InstallPipeline(Path.Combine(sandbox.Root, "installs"), prompt, _ => false);
        const string url = "https://github.com/example/skills/tree/main/demo";
        var request = new Trex.Core.Installs.InstallRequest(Trex.Core.Installs.InstallKind.GitHubSkill, "github:example/skills/demo", "demo", url, "agent");

        var outcome = await pipeline.RunAsync(request, Trex.Core.Installs.GitHubSkillInstall.Actions(manager), Trex.Core.Orchestration.FullAccessPolicy.On, sandbox.Project, default);

        var dialog = Assert.Single(prompt.Shown);
        Assert.Equal(url, dialog.RepositoryUrl);
        Assert.Equal("0123456789012345678901234567890123456789", dialog.Pin);
        Assert.Equal(64, dialog.ContentHash.Length);
        if (allow)
        {
            Assert.Equal(Trex.Core.Installs.InstallStatus.Installed, outcome.Status);
            var skill = Assert.Single(manager.Installed());
            Assert.Equal(dialog.Pin, skill.Manifest.Source!.Commit);
            Assert.Equal(dialog.ContentHash, outcome.Record!.ContentHash);
            Assert.Equal(skill.Id, outcome.Record.LocalId);
            Assert.True(await pipeline.UninstallAsync(request.Id, Trex.Core.Installs.GitHubSkillInstall.Actions(manager), default));
            Assert.Empty(manager.Installed());
        }
        else
        {
            Assert.Equal(Trex.Core.Installs.InstallStatus.Declined, outcome.Status);
            Assert.Empty(manager.Installed());
        }
    }

    /// <summary>
    /// Work order item 134: an agent-requested GitHub install ran without the staged-skill security review that a manual import passes.
    /// Both paths now give the review to the install actions; a review that refuses (a failed scan) leaves nothing installed.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_agent_requested_GitHub_skill_goes_through_the_security_review(bool reviewPasses)
    {
        using var sandbox = new Sandbox("github-install-review");
        var content = "---\nname: Fixture Skill\ndescription: Imported fixture\n---\nInstructions.\n"u8.ToArray();
        var blob = Convert.ToHexString(SHA1.HashData(Encoding.ASCII.GetBytes($"blob {content.Length}\0").Concat(content).ToArray())).ToLowerInvariant();
        using var http = new HttpClient(new GitHubHandler(content, blob));
        var manager = new SkillManager(sandbox.Platform, downloads: http);
        var pipeline = new Trex.Core.Installs.InstallPipeline(Path.Combine(sandbox.Root, "installs"), new Capture(Trex.Core.Installs.InstallChoice.Allow), _ => false);
        const string url = "https://github.com/example/skills/tree/main/demo";
        var request = new Trex.Core.Installs.InstallRequest(Trex.Core.Installs.InstallKind.GitHubSkill, "github:example/skills/demo", "demo", url, "an agent");
        var reviewed = new List<string>();
        ReviewStagedSkill review = (folder, _) => { reviewed.Add(folder); return Task.FromResult(reviewPasses); };

        var outcome = await pipeline.RunAsync(request, Trex.Core.Installs.GitHubSkillInstall.Actions(manager, review), Trex.Core.Orchestration.FullAccessPolicy.On, sandbox.Project, default);

        Assert.NotEmpty(reviewed);
        if (reviewPasses) Assert.Equal(Trex.Core.Installs.InstallStatus.Installed, outcome.Status);
        else
        {
            Assert.NotEqual(Trex.Core.Installs.InstallStatus.Installed, outcome.Status);
            Assert.Empty(manager.Installed());
        }
    }

    [Fact]
    public void The_pinned_link_replaces_the_branch_with_the_commit()
    {
        Assert.Equal("https://github.com/example/skills/tree/0123456789012345678901234567890123456789/demo",
            Trex.Core.Installs.GitHubSkillInstall.PinnedUrl("https://github.com/example/skills/tree/main/demo?tab=readme", "0123456789012345678901234567890123456789"));
    }

    private sealed class GitHubHandler(byte[] content, string blob, bool blockMetadata = false, string branch = "main") : HttpMessageHandler
    {
        public int RawRequests { get; private set; }
        public TaskCompletionSource MetadataStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (blockMetadata && path.EndsWith("/commits/main", StringComparison.Ordinal))
            {
                MetadataStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            if (Uri.UnescapeDataString(path).EndsWith("/commits/" + branch, StringComparison.Ordinal))
                return await Json("{\"sha\":\"0123456789012345678901234567890123456789\"}");
            if (path.EndsWith("/commits/0123456789012345678901234567890123456789", StringComparison.Ordinal))
                return await Json("{\"sha\":\"0123456789012345678901234567890123456789\"}");
            if (path.Contains("/commits/", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (path.EndsWith("/git/trees/0123456789012345678901234567890123456789", StringComparison.Ordinal))
                return await Json(System.Text.Json.JsonSerializer.Serialize(new { truncated = false, tree = new[] { new { path = "demo/SKILL.md", mode = "100644", type = "blob", size = content.Length, sha = blob } } }));
            RawRequests++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
        }

        private static Task<HttpResponseMessage> Json(string json) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });
    }
}
