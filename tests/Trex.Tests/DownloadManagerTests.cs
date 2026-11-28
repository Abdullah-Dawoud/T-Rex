using System.Net;
using System.Security.Cryptography;
using System.Net.Http.Headers;
using Trex.Core.Downloads;

namespace Trex.Tests;

public sealed class DownloadManagerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pinned_partial_resumes_or_restarts_when_server_ignores_range(bool honorsRange)
    {
        using var sandbox = new Sandbox("download-range");
        var destination = Path.Combine(sandbox.Home, "artifact.bin");
        var source = new Uri("https://fixture.test/file");
        byte[] complete = [1, 2, 3, 4];
        await File.WriteAllBytesAsync(destination + ".partial", complete[..2]);
        await File.WriteAllTextAsync(destination + ".partial.json", System.Text.Json.JsonSerializer.Serialize(new { Source = source.AbsoluteUri, Validator = (object?)null }));
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new RangeHandler(honorsRange, complete)));
        var operation = manager.Start(new("range", "Fixture", "Test", "fixture.test", source, null, complete.Length, destination, Convert.ToHexString(SHA256.HashData(complete))));
        await operation.Completion;
        Assert.Equal(complete, await File.ReadAllBytesAsync(destination));
        Assert.Equal(DownloadState.Ready, operation.Snapshot.State);
    }

    [Fact]
    public async Task Hash_mismatch_never_publishes_a_completed_artifact()
    {
        using var sandbox = new Sandbox("download-hash-failure");
        var destination = Path.Combine(sandbox.Home, "artifact.bin");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([1, 2, 3, 4])));
        var operation = manager.Start(new("hash", "Fixture", "Test", "fixture.test", new Uri("https://fixture.test/file"), null, 4, destination, new string('0', 64)));
        await Assert.ThrowsAsync<InvalidDataException>(() => operation.Completion);
        Assert.Equal(DownloadState.Failed, operation.Snapshot.State);
        Assert.False(File.Exists(destination));
    }

    private sealed class RangeHandler(bool honorsRange, byte[] complete) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("bytes=2-", request.Headers.Range?.ToString());
            var response = new HttpResponseMessage(honorsRange ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            { Content = new ByteArrayContent(honorsRange ? complete[2..] : complete) };
            if (honorsRange) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(2, 3, complete.Length);
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task Waiting_for_response_headers_is_cancellable_and_has_a_deadline()
    {
        using var sandbox = new Sandbox("download-headers");
        var request = new DownloadRequest("headers", "Fixture", "Test", "fixture.test", new Uri("https://fixture.test/file"), null, null, Path.Combine(sandbox.Home, "artifact.bin"));
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new WaitingHandler()));
        var waiting = manager.Start(request);
        Assert.True(waiting.Snapshot.CanCancel);
        Assert.Equal(DownloadState.Cancelled, Assert.Single(new DownloadManager(sandbox.Home, new HttpClient(new WaitingHandler())).GetAll()).State);
        Assert.True(manager.Cancel(request.Id));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.Completion);
        Assert.Equal(DownloadState.Cancelled, waiting.Snapshot.State);
        var bounded = new DownloadManager(sandbox.Home, new HttpClient(new WaitingHandler()), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), 1024, TimeSpan.FromMilliseconds(25));
        var timed = bounded.Start(request);
        await Assert.ThrowsAsync<TimeoutException>(() => timed.Completion);
        Assert.Equal(DownloadState.Failed, timed.Snapshot.State);
    }
    [Fact]
    public async Task Download_is_profile_scoped_persisted_and_hash_verified_cache_is_reused()
    {
        using var sandbox = new Sandbox("download-manager");
        var bytes = "verified artifact"u8.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var handler = new BytesHandler(bytes);
        var destination = Path.Combine(sandbox.Home, "owned", "artifact.bin");
        var request = new DownloadRequest("fixture", "Fixture", "Test artifact", "fixture.test", new Uri("https://fixture.test/file"), null, bytes.Length, destination, hash);
        var manager = new DownloadManager(sandbox.Home, new HttpClient(handler));
        var operation = manager.Start(request);
        await operation.Completion;
        Assert.Equal(DownloadState.Ready, operation.Snapshot.State);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(destination));
        Assert.True(File.Exists(Path.Combine(sandbox.Home, "downloads", "downloads.json")));

        var secondHandler = new BytesHandler([]);
        var reloaded = new DownloadManager(sandbox.Home, new HttpClient(secondHandler));
        var reused = reloaded.Start(request);
        await reused.Completion;
        Assert.Equal(DownloadState.Ready, reused.Snapshot.State);
        Assert.Equal(0, secondHandler.RequestCount);
    }

    [Fact]
    public async Task Download_rejects_destination_outside_approved_roots()
    {
        using var sandbox = new Sandbox("download-root");
        var outside = Path.Combine(sandbox.Root, "outside.bin");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler("x"u8.ToArray())));
        var request = new DownloadRequest("outside", "Fixture", "Test", "fixture.test", new Uri("https://fixture.test/file"), null, null, outside);
        var operation = manager.Start(request);
        await Assert.ThrowsAsync<IOException>(() => operation.Completion);
        Assert.False(File.Exists(outside));
    }

    [Fact]
    public void Cancel_cancels_registered_external_install_operation()
    {
        using var sandbox = new Sandbox("download-external-cancel");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        var operation = manager.RegisterExternalOperation("external-fixture", "Fixture package", "Package install", "fixture registry",
            new Uri("https://registry.fixture.test/"), null, Path.Combine(sandbox.Home, "tools", "fixture"));

        Assert.True(manager.GetAll().Single().CanCancel);
        Assert.True(manager.Cancel("external-fixture"));
        Assert.True(operation.CancellationToken.IsCancellationRequested);
        operation.Cancelled();
        Assert.Equal(DownloadState.Cancelled, operation.Snapshot.State);
    }

    [Fact]
    public async Task Start_refuses_duplicate_external_operation_while_download_is_queued()
    {
        using var sandbox = new Sandbox("download-duplicate-active");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new WaitingHandler()));
        var destination = Path.Combine(sandbox.Home, "owned", "artifact.bin");
        var request = new DownloadRequest("same-id", "Fixture", "Test", "fixture.test", new Uri("https://fixture.test/file"), null, null, destination);
        var operation = manager.Start(request);
        Assert.Equal(DownloadState.Queued, operation.Snapshot.State);
        Assert.Throws<InvalidOperationException>(() => manager.RegisterExternalOperation("same-id", "Fixture", "Install", "fixture.test",
            new Uri("https://fixture.test/"), null, destination));
        operation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.Completion);
    }

    [Fact]
    public async Task Download_idle_timeout_is_bounded_and_reported_as_failure()
    {
        using var sandbox = new Sandbox("download-idle-timeout");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new StallingHandler()), null,
            TimeSpan.FromMilliseconds(25), TimeSpan.FromSeconds(2), 1024);
        var request = new DownloadRequest("stall", "Stall fixture", "Timeout test", "fixture.test", new Uri("https://fixture.test/file"), null, 4,
            Path.Combine(sandbox.Home, "owned", "stall.bin"));
        var operation = manager.Start(request);
        await Assert.ThrowsAsync<TimeoutException>(() => operation.Completion);
        Assert.Equal(DownloadState.Failed, operation.Snapshot.State);
        Assert.Contains("stopped receiving", operation.Snapshot.Error);
    }

    [Fact]
    public async Task Download_rejects_declared_unknown_size_above_cap_before_writing()
    {
        using var sandbox = new Sandbox("download-size-limit");
        var target = Path.Combine(sandbox.Home, "owned", "too-large.bin");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler("too large"u8.ToArray())), null,
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), 2);
        var request = new DownloadRequest("too-large", "Large fixture", "Size limit test", "fixture.test", new Uri("https://fixture.test/file"), null, null, target);
        var operation = manager.Start(request);
        await Assert.ThrowsAsync<InvalidDataException>(() => operation.Completion);
        Assert.False(File.Exists(target + ".partial"));
        Assert.Equal(0, operation.Snapshot.BytesReceived);
    }

    [Fact]
    public async Task Failed_external_operation_cannot_retry_as_raw_download_after_reload()
    {
        using var sandbox = new Sandbox("download-external-retry");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        var operation = manager.RegisterExternalOperation("external-failed", "Fixture", "Install", "fixture registry",
            new Uri("https://registry.fixture.test/"), null, Path.Combine(sandbox.Home, "tools", "fixture"));
        operation.Fail("fixture failure");
        var reloaded = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        Assert.True(reloaded.GetAll().Single().IsExternal);
        Assert.False(reloaded.GetAll().Single().CanRetry);
        Assert.Throws<InvalidOperationException>(() => reloaded.RetryAsync("external-failed"));
    }

    [Fact]
    public void External_operation_with_truthful_global_destination_metadata_survives_reload()
    {
        using var sandbox = new Sandbox("download-external-destination");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        var operation = manager.RegisterExternalOperation("agent-install-test", "Install Test Agent", "Global npm package installation",
            "Test Agent", new Uri("https://example.test/install"), null, "Global npm prefix: C:\\outside\\npm");
        operation.Fail("fixture install failure");

        var reloaded = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        var snapshot = Assert.Single(reloaded.GetAll());
        Assert.True(snapshot.IsExternal);
        Assert.Equal("Global npm prefix: C:\\outside\\npm", snapshot.Destination);
        Assert.False(snapshot.CanRetry);
    }

    [Fact]
    public async Task Explicit_group_identity_survives_reload_and_retry_group_retries_only_failed_child()
    {
        using var sandbox = new Sandbox("download-group-retry");
        var group = new DownloadGroup("skill-import-parent", "Example skill", "Import pinned skill package", IsOwner: false);
        var failing = new DownloadManager(sandbox.Home, new HttpClient(new FailReadmeHandler()));
        var first = failing.Start(new DownloadRequest("file-failed", "README.md", "Skill file", "GitHub",
            new Uri("https://fixture.test/readme"), null, null, Path.Combine(sandbox.Home, "cache", "readme"), Group: group));
        await Assert.ThrowsAsync<HttpRequestException>(() => first.Completion);
        var sibling = failing.Start(new DownloadRequest("file-ready", "SKILL.md", "Skill file", "GitHub",
            new Uri("https://fixture.test/skill"), null, 2, Path.Combine(sandbox.Home, "cache", "skill"), Group: group));
        await sibling.Completion;

        var reopened = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler("ok"u8.ToArray())));
        Assert.All(reopened.GetAll(), item => Assert.Equal(group.Id, item.Group?.Id));
        var retries = reopened.RetryGroup(group.Id);

        var retried = Assert.Single(retries);
        await retried.Completion;
        Assert.Equal(DownloadState.Ready, reopened.GetAll().Single(item => item.Id == "file-failed").State);
        Assert.Equal(DownloadState.Ready, reopened.GetAll().Single(item => item.Id == "file-ready").State);
    }

    [Fact]
    public async Task Permission_checked_retry_remains_retryable_after_another_network_failure()
    {
        using var sandbox = new Sandbox("download-repeat-retry");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new FailReadmeHandler()));
        var first = manager.Start(new DownloadRequest("retry", "README.md", "Skill file", "GitHub",
            new Uri("https://fixture.test/readme"), null, null, Path.Combine(sandbox.Home, "downloads", "readme")));
        await Assert.ThrowsAsync<HttpRequestException>(() => first.Completion);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var retry = manager.RetryAsync("retry", canContinue: () => true);
            await Assert.ThrowsAsync<HttpRequestException>(() => retry.Completion);
            Assert.True(retry.Snapshot.CanRetry);
            Assert.False(retry.Snapshot.RequiresOwnerAuthorization);
        }
    }

    [Fact]
    public void External_registration_immediately_notifies_open_download_views()
    {
        using var sandbox = new Sandbox("download-register-notify");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        var notifications = 0;
        manager.Changed += () => notifications++;
        var operation = manager.RegisterExternalOperation("setup", "Package", "Install", "Fixture",
            new Uri("https://fixture.test/package"), null, "External package cache");
        Assert.Equal(1, notifications);
        Assert.Equal(DownloadState.Installing, operation.Snapshot.State);
        operation.Cancelled();
    }

    [Fact]
    public async Task Group_cancel_cancels_all_active_children_and_owner_approval_stays_required()
    {
        using var sandbox = new Sandbox("download-group-cancel");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new WaitingHandler()));
        var group = new DownloadGroup("package-parent", "Fixture package", "Install pinned package", IsOwner: false);
        var first = manager.Start(new DownloadRequest("child-one", "one", "Package file", "fixture",
            new Uri("https://fixture.test/one"), null, null, Path.Combine(sandbox.Home, "one"), Group: group));
        var second = manager.Start(new DownloadRequest("child-two", "Package file", "Package file", "fixture",
            new Uri("https://fixture.test/two"), null, null, Path.Combine(sandbox.Home, "two"), Group: group));

        Assert.Equal(2, manager.CancelGroup(group.Id));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.Completion);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.Completion);

        var guardedGroup = new DownloadGroup("guarded-parent", "Guarded package", "Owner reviewed package", IsOwner: false);
        var guarded = manager.Start(new DownloadRequest("guarded-child", "child", "Package file", "fixture",
            new Uri("https://fixture.test/guarded"), null, null, Path.Combine(sandbox.Home, "guarded"), Group: guardedGroup), canContinue: () => false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => guarded.Completion);
        Assert.Empty(manager.RetryGroup(guardedGroup.Id));
    }

    [Fact]
    public async Task Deleting_ready_file_keeps_history_and_shared_file_is_protected()
    {
        using var sandbox = new Sandbox("download-remove-file");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler("ok"u8.ToArray())));
        var group = new DownloadGroup("remove-group", "Fixture", "Test", IsOwner: false);
        var destination = Path.Combine(sandbox.Home, "downloads", "owned", "ready.bin");
        var first = manager.Start(new DownloadRequest("first", "first", "Test", "fixture", new Uri("https://fixture.test/one"), null, 2, destination, Group: group));
        await first.Completion;
        var second = manager.Start(new DownloadRequest("second", "second", "Test", "fixture", new Uri("https://fixture.test/two"), null, 2, destination, Group: group));
        await second.Completion;

        Assert.False(manager.CanRemoveDownloadedFile("first"));
        Assert.False(manager.RemoveDownloadedFile("first"));
        Assert.False(manager.RemoveHistory("first"));
        Assert.False(manager.CanRemoveDownloadedFile("second"));
        Assert.False(manager.RemoveDownloadedFile("second"));
        Assert.True(File.Exists(destination));

        var separate = manager.Start(new DownloadRequest("separate", "separate", "Test", "fixture", new Uri("https://fixture.test/separate"), null, 2,
            Path.Combine(sandbox.Home, "downloads", "owned", "separate.bin")));
        await separate.Completion;
        Assert.True(separate.Snapshot.OwnsDownloadedFile);
        Assert.True(manager.RemoveDownloadedFile("separate"));
        Assert.Equal(DownloadState.Removed, manager.GetAll().Single(item => item.Id == "separate").State);
        Assert.True(manager.RemoveHistory("separate"));
        Assert.True(File.Exists(Path.Combine(sandbox.Home, "downloads", "downloads.json")));
        Assert.Contains(manager.GetAll(), item => item.Id == "second" && item.State == DownloadState.Ready);
        Assert.False(File.Exists(Path.Combine(sandbox.Home, "downloads", "owned", "separate.bin")));
    }

    [Fact]
    public async Task Installed_group_owner_keeps_child_file_protected_after_history_removal_attempt()
    {
        using var sandbox = new Sandbox("download-installed-group-protection");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler("ok"u8.ToArray())));
        var group = new DownloadGroup("installed-parent", "Fixture package", "Install", IsOwner: true);
        var owner = manager.RegisterExternalOperation(group.Id, group.Title, group.Purpose, "fixture", new Uri("https://fixture.test/"), null,
            Path.Combine(sandbox.Home, "tools", "fixture"), group: group);
        var childGroup = group with { IsOwner = false };
        var destination = Path.Combine(sandbox.Home, "downloads", "owned", "shared.bin");
        var file = manager.Start(new DownloadRequest("installed-child", "shared.bin", "Package file", "fixture",
            new Uri("https://fixture.test/file"), null, 2, destination, Group: childGroup));
        await file.Completion;
        owner.Complete(installed: true);

        Assert.True(manager.GetAll().Single(item => item.Id == "installed-child").ProtectedByInstall);
        Assert.False(manager.CanRemoveDownloadedFile("installed-child"));
        Assert.False(manager.RemoveDownloadedFile("installed-child"));
        Assert.False(manager.RemoveHistory(group.Id));
        var reopened = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        Assert.False(reopened.CanRemoveDownloadedFile("installed-child"));
        Assert.True(File.Exists(destination));
    }

    [Fact]
    public async Task Group_file_removal_requires_every_owned_file_and_marks_history_removed()
    {
        using var sandbox = new Sandbox("download-group-file-removal");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler("ok"u8.ToArray())));
        var group = new DownloadGroup("failed-parent", "Fixture import", "Import", IsOwner: true);
        var owner = manager.RegisterExternalOperation(group.Id, group.Title, group.Purpose, "fixture", new Uri("https://fixture.test/"), null,
            Path.Combine(sandbox.Home, "downloads", "import"), group: group);
        var childGroup = group with { IsOwner = false };
        var destination = Path.Combine(sandbox.Home, "downloads", "owned", "group.bin");
        var child = manager.Start(new DownloadRequest("group-child", "group.bin", "Import file", "fixture",
            new Uri("https://fixture.test/file"), null, 2, destination, Group: childGroup));
        await child.Completion;
        owner.Fail("Import failed.");

        Assert.True(manager.CanRemoveDownloadedGroup(group.Id));
        Assert.True(manager.RemoveDownloadedGroup(group.Id));
        Assert.False(File.Exists(destination));
        Assert.Equal(DownloadState.Removed, manager.GetAll().Single(item => item.Id == "group-child").State);
    }

    [Fact]
    public async Task Matching_preexisting_cache_is_not_claimed_as_owned_or_deletable()
    {
        using var sandbox = new Sandbox("download-cached-unowned");
        var destination = Path.Combine(sandbox.Home, "downloads", "cached.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllBytesAsync(destination, "ok"u8.ToArray());
        var hash = Convert.ToHexString(SHA256.HashData("ok"u8.ToArray()));
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        var operation = manager.Start(new DownloadRequest("cached", "Cached", "Cache check", "fixture",
            new Uri("https://fixture.test/file"), null, 2, destination, hash));
        await operation.Completion;

        Assert.Equal(DownloadState.Ready, operation.Snapshot.State);
        Assert.False(operation.Snapshot.OwnsDownloadedFile);
        Assert.False(manager.CanRemoveDownloadedFile("cached"));
        Assert.False(manager.RemoveDownloadedFile("cached"));
        Assert.True(File.Exists(destination));
    }

    [Fact]
    public async Task Group_file_removal_prevalidates_every_child_before_deleting_any()
    {
        using var sandbox = new Sandbox("download-group-prevalidate-delete");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler("ok"u8.ToArray())));
        var group = new DownloadGroup("group-preflight", "Fixture import", "Import", IsOwner: true);
        var owner = manager.RegisterExternalOperation(group.Id, group.Title, group.Purpose, "fixture", new Uri("https://fixture.test/"), null,
            Path.Combine(sandbox.Home, "downloads", "import"), group: group);
        var firstPath = Path.Combine(sandbox.Home, "downloads", "owned", "first.bin");
        var secondPath = Path.Combine(sandbox.Home, "downloads", "owned", "second.bin");
        foreach (var (id, path) in new[] { ("first-child", firstPath), ("second-child", secondPath) })
        {
            var child = manager.Start(new DownloadRequest(id, id, "Import file", "fixture", new Uri("https://fixture.test/" + id), null, 2,
                path, Group: group with { IsOwner = false }));
            await child.Completion;
        }
        owner.Fail("Import failed.");
        File.Delete(secondPath);

        Assert.False(manager.CanRemoveDownloadedGroup(group.Id));
        Assert.False(manager.RemoveDownloadedGroup(group.Id));
        Assert.True(File.Exists(firstPath));
    }

    [Theory]
    [InlineData("https://fixture.test/file?token=secret-value")]
    [InlineData("https://user:secret-value@fixture.test/file")]
    public void Start_rejects_secret_bearing_source_without_persisting_it(string source)
    {
        using var sandbox = new Sandbox("download-secret-source");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        var request = new DownloadRequest("secret-source", "Fixture", "Test", "fixture.test", new Uri(source), null, null,
            Path.Combine(sandbox.Home, "owned", "artifact.bin"));

        Assert.Throws<ArgumentException>(() => manager.Start(request));
        var ledger = Path.Combine(sandbox.Home, "downloads", "downloads.json");
        Assert.False(File.Exists(ledger));
    }

    [Fact]
    public void Corrupt_null_and_oversized_ledger_records_are_ignored_safely()
    {
        using var sandbox = new Sandbox("download-corrupt-ledger");
        var ledger = Path.Combine(sandbox.Home, "downloads", "downloads.json");
        Directory.CreateDirectory(Path.GetDirectoryName(ledger)!);
        File.WriteAllText(ledger, "[null,{\"Id\":null,\"Source\":null}]");
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        Assert.Empty(manager.GetAll());

        using (var oversized = new FileStream(ledger, FileMode.Create, FileAccess.Write, FileShare.None))
            oversized.SetLength(16 * 1024 * 1024 + 1);
        var reload = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        Assert.Empty(reload.GetAll());
    }

    [Fact]
    public async Task Failure_text_is_redacted_before_snapshot_or_ledger_persistence()
    {
        using var sandbox = new Sandbox("download-redacted-error");
        const string secret = "signed-secret-value";
        var manager = new DownloadManager(sandbox.Home, new HttpClient(new ThrowingHandler(secret)));
        var request = new DownloadRequest("failure", "Fixture", "Test", "fixture.test", new Uri("https://fixture.test/file"), null, null,
            Path.Combine(sandbox.Home, "owned", "artifact.bin"));
        var operation = manager.Start(request);

        await Assert.ThrowsAsync<HttpRequestException>(() => operation.Completion);
        Assert.DoesNotContain(secret, operation.Snapshot.Error);
        Assert.DoesNotContain(secret, await File.ReadAllTextAsync(Path.Combine(sandbox.Home, "downloads", "downloads.json")));
    }

    [Fact]
    public async Task Resume_stops_when_network_permission_has_been_revoked()
    {
        using var sandbox = new Sandbox("download-resume-permission");
        var handler = new PartialThenFailHandler();
        var manager = new DownloadManager(sandbox.Home, new HttpClient(handler));
        var request = new DownloadRequest("resume-permission", "Fixture", "Test", "fixture.test", new Uri("https://fixture.test/file"), null, null,
            Path.Combine(sandbox.Home, "owned", "artifact.bin"));
        var first = manager.Start(request);
        await Assert.ThrowsAsync<IOException>(() => first.Completion);
        Assert.True(first.Snapshot.Resumable);
        var requestsBeforeResume = handler.RequestCount;

        var resumed = manager.ResumeAsync("resume-permission", canContinue: () => false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => resumed.Completion);
        Assert.Equal(requestsBeforeResume, handler.RequestCount);
        Assert.Equal(DownloadState.Failed, resumed.Snapshot.State);
    }

    [Fact]
    public async Task Guarded_download_requires_owning_setup_authorization_after_reload()
    {
        using var sandbox = new Sandbox("download-owner-authorization");
        var destination = Path.Combine(sandbox.Home, "owned", "artifact.bin");
        var request = new DownloadRequest("guarded", "Fixture", "Test", "fixture.test", new Uri("https://fixture.test/file"), null, null, destination);
        var firstManager = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        var denied = firstManager.Start(request, canContinue: () => false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => denied.Completion);
        Assert.True(denied.Snapshot.RequiresOwnerAuthorization);
        Assert.False(denied.Snapshot.CanRetry);

        var reloaded = new DownloadManager(sandbox.Home, new HttpClient(new BytesHandler([])));
        Assert.True(reloaded.GetAll().Single().RequiresOwnerAuthorization);
        Assert.Throws<InvalidOperationException>(() => reloaded.ResumeAsync("guarded"));
        Assert.Throws<InvalidOperationException>(() => reloaded.RetryAsync("guarded"));
        Assert.Throws<InvalidOperationException>(() => reloaded.Start(request));

        var authorized = reloaded.Start(request, canContinue: () => true);
        await authorized.Completion;
        Assert.Equal(DownloadState.Ready, authorized.Snapshot.State);
        Assert.True(authorized.Snapshot.RequiresOwnerAuthorization);
    }

    private sealed class BytesHandler(byte[] bytes) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }

    private sealed class ThrowingHandler(string secret) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException($"failed https://fixture.test/file?token={secret}");
    }

    private sealed class FailReadmeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/readme") throw new HttpRequestException("fixture readme failure");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("ok"u8.ToArray()) });
        }
    }

    private sealed class PartialThenFailHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new PartialThenFailStream()) };
            response.Headers.ETag = new EntityTagHeaderValue("\"fixture-v1\"");
            return Task.FromResult(response);
        }
    }

    private sealed class PartialThenFailStream : Stream
    {
        private bool _sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent) throw new IOException("fixture stream stopped");
            _sent = true;
            buffer.Span[0] = 1;
            return ValueTask.FromResult(1);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StallingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) };
            response.Headers.ETag = new EntityTagHeaderValue("\"fixture-v1\"");
            response.Content.Headers.ContentLength = 4;
            return Task.FromResult(response);
        }
    }

    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class WaitingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var completion = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
            return completion.Task;
        }
    }
}
