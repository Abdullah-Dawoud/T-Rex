using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Trex.Core;
using Trex.Core.Connections;
using Trex.Core.Runtime;
using Trex.Core.Settings;
using Trex.Core.Skills;

namespace Trex.Tests;

public sealed class TrexInstallRepairTests
{
    [Theory]
    [InlineData("npx", "safe-package@latest")]
    [InlineData("npx", "safe-package@next")]
    [InlineData("uvx", "safe-package==latest")]
    public void Mutable_package_tags_are_not_presented_as_pinned_versions(string command, string package)
        => Assert.Null(PackageRef.Parse(command, [package]));

    [Fact]
    public async Task Managed_package_rejects_unsafe_paths_and_cancellation_before_changing_previous_files()
    {
        using var box = new Sandbox("managed-install-validation");
        var manager = new ManagedPackages(box.Platform, new ProcessRunner(box.Platform));
        var safe = new PackageRef("npm", "safe-package", "1.0.0", "", []);
        await Assert.ThrowsAsync<ArgumentException>(() => manager.InstallAsync("../escape", safe, null, default));
        foreach (var invalid in new[]
        {
            safe with { Version = "../../escape" }, safe with { Kind = "unknown" },
            safe with { Name = "--unsafe" }, new PackageRef("pypi", "safe-package", "1.0.0", "../escape", [])
        })
            await Assert.ThrowsAsync<InstallFailedException>(() => manager.InstallAsync("safe-package", invalid, null, default));
        Assert.False(Directory.Exists(manager.Root));
        var target = Path.Combine(manager.Location("safe-package"), "1.0.0"); Directory.CreateDirectory(target);
        var marker = Path.Combine(target, "previous.txt"); File.WriteAllText(marker, "retained");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.InstallAsync("safe-package", safe, null, new CancellationToken(true)));
        Assert.Equal("retained", File.ReadAllText(marker));
        Assert.Single(Directory.GetDirectories(manager.Location("safe-package")));
    }

    private const string Content = "---\nname: pinned-fixture\ndescription: Inspect pinned source.\n---\nRead evidence.";
    private static SkillManifest Manifest(string content = Content, string version = "1") => new()
    {
        Id = "pinned-fixture", Name = "Pinned fixture", Kind = SkillKind.Instructions, Version = version,
        Trust = SkillTrust.Community, Permissions = [SkillPermission.ReadFiles],
        Source = new() { Repository = "fixture/repository", Commit = new string('a', 40),
            Files = [new() { Path = "SKILL.md", Size = Encoding.UTF8.GetByteCount(content),
                Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant() }] }
    };

    [Fact]
    public async Task Pinned_http_fixture_download_verify_install_enable_attach_supply_update_and_rollback()
    {
        using var box = new Sandbox("install-http");
        using var source = new RepositoryFixture(Content);
        using var http = new HttpClient(source, disposeHandler: false);
        var manager = new SkillManager(box.Platform, downloads: http);
        var manifest = Manifest();
        Assert.Empty(SkillManager.ValidateManifest(manifest));
        var installed = await manager.InstallAsync(manifest,
            new Dictionary<SkillPermission, PermissionChoice> { [SkillPermission.ReadFiles] = PermissionChoice.AlwaysAllow }, null, default);
        Assert.True(installed.Enabled); Assert.Null(manager.IntegrityProblem(installed));
        var settings = new TrexSettings(); settings.EnabledAgents.Add("codex");
        var setup = new SkillSetupService(manager, settings, () => { });
        var attached = await setup.ApplyAsync(installed.Id, "team", true, true, null, default);
        Assert.True(attached.Attached); Assert.True(attached.Validated);
        Assert.Single(manager.ForRequest(null, pinnedSkillIds: settings.TeamSkills["team"]).Instructions);
        Assert.Contains(source.Requests, uri => uri.AbsolutePath == "/fixture/repository/" + new string('a', 40) + "/SKILL.md");
        manager.SetEnabled(installed.Id, false);
        manager.SetPermission(installed.Id, SkillPermission.ReadFiles, PermissionChoice.Deny);
        source.Content = Content + "\nVersion two.";
        var updated = await manager.InstallAsync(Manifest(source.Content, "2"), null, null, default);
        Assert.False(updated.Enabled); Assert.Equal(PermissionChoice.Deny, updated.PermissionChoices[SkillPermission.ReadFiles]);
        Assert.True(manager.HasRollback(installed.Id));
        var previous = manager.Rollback(installed.Id);
        Assert.Equal("1", previous.Manifest.Version); Assert.False(previous.Enabled);
        Assert.Equal(PermissionChoice.Deny, previous.PermissionChoices[SkillPermission.ReadFiles]);
        Assert.Equal(Content, File.ReadAllText(Path.Combine(previous.Folder, "SKILL.md")));
        Assert.Null(manager.IntegrityProblem(previous));
    }

    [Fact]
    public async Task Checksum_failure_keeps_previous_install_and_records_verify_repair_guidance()
    {
        using var box = new Sandbox("install-checksum");
        using var source = new RepositoryFixture(Content); using var http = new HttpClient(source, disposeHandler: false);
        var manager = new SkillManager(box.Platform, downloads: http);
        await manager.InstallAsync(Manifest(), null, null, default);
        source.Content = "untrusted replacement";
        var failure = await Assert.ThrowsAsync<SkillException>(() => manager.InstallAsync(Manifest("expected new content", version: "2"), null, null, default));
        Assert.Equal("Verify", failure.Stage); Assert.False(failure.Retryable); Assert.Contains("checksum", failure.NextAction);
        Assert.Equal("1", manager.Installed().Single().Manifest.Version);
        Assert.Null(manager.IntegrityProblem(manager.Installed().Single()));
    }

    [Fact]
    public async Task Invalid_manifest_never_downloads_and_unrecorded_content_never_attaches()
    {
        using var box = new Sandbox("install-malicious");
        using var source = new RepositoryFixture(Content); using var http = new HttpClient(source, disposeHandler: false);
        var manager = new SkillManager(box.Platform, downloads: http);
        var malicious = Manifest(); malicious.Source!.Files.Add(new() { Path = "../escape.ps1", Sha256 = new string('a', 64), Size = 1 });
        var failure = await Assert.ThrowsAsync<SkillException>(() => manager.InstallAsync(malicious, null, null, default));
        Assert.Equal("Review", failure.Stage); Assert.Empty(source.Requests);
        var installed = await manager.InstallAsync(Manifest(), null, null, default);
        File.WriteAllText(Path.Combine(installed.Folder, "unexpected.ps1"), "unexpected");
        var settings = new TrexSettings(); settings.EnabledAgents.Add("codex");
        var result = await new SkillSetupService(manager, settings, () => { }).ApplyAsync(installed.Id, "team", true, true, null, default);
        Assert.False(result.Validated); Assert.False(result.Attached); Assert.Contains("repair", result.Detail);
        Assert.Empty(manager.ForRequest(null).Instructions);
    }

    [Fact]
    public async Task Registry_write_failure_restores_current_and_previous_packages()
    {
        // Windows sharing locks provide a real registry-write failure while keeping reads available.
        if (!OperatingSystem.IsWindows()) return;
        using var box = new Sandbox("install-commit-failure");
        using var source = new RepositoryFixture(Content); using var http = new HttpClient(source, disposeHandler: false);
        var manager = new SkillManager(box.Platform, downloads: http);
        await manager.InstallAsync(Manifest(), null, null, default);
        source.Content = Content + "\nSecond version.";
        await manager.InstallAsync(Manifest(source.Content, "2"), null, null, default);
        var registry = Path.Combine(box.Platform.Paths.Skills, "installed.json");
        using (var held = new FileStream(registry, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            source.Content = Content + "\nThird version.";
            var failure = await Assert.ThrowsAsync<SkillException>(() => manager.InstallAsync(Manifest(source.Content, "3"), null, null, default));
            Assert.Equal("Install", failure.Stage); Assert.True(failure.Retryable);
            Assert.Equal("2", manager.Installed().Single().Manifest.Version);
            Assert.Null(manager.IntegrityProblem(manager.Installed().Single()));
            var rollbackFailure = Record.Exception(() => manager.Rollback("pinned-fixture"));
            Assert.True(rollbackFailure is IOException or UnauthorizedAccessException, rollbackFailure?.ToString() ?? "Rollback unexpectedly succeeded.");
            Assert.Equal("2", manager.Installed().Single().Manifest.Version);
            Assert.Null(manager.IntegrityProblem(manager.Installed().Single()));
        }
        var restored = manager.Rollback("pinned-fixture");
        Assert.Equal("1", restored.Manifest.Version); Assert.Null(manager.IntegrityProblem(restored));
    }

    // Only the injected transport translates the pinned HTTPS source into a loopback HTTP fixture.
    // Production URL construction, checksum validation, bounds and install/promotion remain unchanged.
    private sealed class RepositoryFixture : HttpMessageHandler
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly HttpClient _forward = new(new SocketsHttpHandler { UseProxy = false });
        private readonly Task _server;
        public string Content { get; set; }
        public List<Uri> Requests { get; } = [];
        public RepositoryFixture(string content)
        {
            Content = content; _listener.Start();
            _server = ServeAsync();
        }
        private async Task ServeAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    await using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    while (await reader.ReadLineAsync(_stop.Token) is { Length: > 0 }) { }
                    var body = Encoding.UTF8.GetBytes(Content);
                    var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(headers, _stop.Token); await stream.WriteAsync(body, _stop.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (SocketException) when (_stop.IsCancellationRequested) { }
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https", request.RequestUri!.Scheme); Assert.Equal("raw.githubusercontent.com", request.RequestUri.Host);
            Requests.Add(request.RequestUri);
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            var response = await _forward.GetAsync($"http://127.0.0.1:{port}" + request.RequestUri.PathAndQuery, cancellationToken);
            response.RequestMessage = request;
            return response;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _stop.Cancel(); _listener.Stop(); _forward.Dispose();
                _server.GetAwaiter().GetResult(); _stop.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
