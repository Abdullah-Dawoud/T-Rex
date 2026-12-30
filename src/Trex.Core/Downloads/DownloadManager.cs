using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Trex.Core.Runtime;

namespace Trex.Core.Downloads;

public enum DownloadState { Queued, Downloading, Verifying, Ready, Installing, Installed, Failed, Cancelled, Paused, Removed, Activating }

/// <summary>Human-readable, profile-owned description for one artifact transfer.</summary>
public sealed record DownloadRequest(string Id, string Name, string Purpose, string Publisher, Uri Source,
    string? License, long? ExpectedBytes, string Destination, string? ExpectedSha256 = null, DownloadGroup? Group = null);

/// <summary>Explicit durable parent job/package identity for related transfers.</summary>
public sealed record DownloadGroup(string Id, string Title, string Purpose, bool IsOwner = false, long? PlannedBytes = null, bool Staged = false);

public sealed record DownloadSnapshot(string Id, string Name, string Purpose, string Publisher, string Source,
    string? License, long? ExpectedBytes, string Destination, string? ExpectedSha256, DownloadState State,
    long BytesReceived, double? BytesPerSecond, TimeSpan? Eta, string? Error, DateTimeOffset UpdatedAt,
    bool Resumable)
{
    public DownloadState Status => State;
    public long DownloadedBytes => BytesReceived;
    public long? TotalBytes => ObservedTotalBytes ?? ExpectedBytes;
    public double? Speed => BytesPerSecond;
    public string Integrity => ExpectedSha256 is { Length: > 0 } && State is (DownloadState.Ready or DownloadState.Installed) ? "SHA-256 verified" : ExpectedSha256 is { Length: > 0 } ? "SHA-256 required" : "Unverified";
    public string? Detail { get; init; }
    public long? ObservedTotalBytes { get; init; }
    public DownloadGroup? Group { get; init; }
    public bool OwnsDownloadedFile { get; init; }
    public bool ProtectedByInstall { get; init; }
    public bool CanPause => State == DownloadState.Downloading;
    public bool CanCancel => DownloadManager.IsActive(State);
    public bool IsExternal { get; init; }
    public bool RequiresOwnerAuthorization { get; init; }
    public bool CanResume => !IsExternal && !RequiresOwnerAuthorization && Group?.Staged != true && State is (DownloadState.Paused or DownloadState.Cancelled or DownloadState.Failed) && Resumable;
    public bool CanRetry => !IsExternal && !RequiresOwnerAuthorization && Group?.Staged != true && State is (DownloadState.Failed or DownloadState.Cancelled or DownloadState.Paused);
}

/// <summary>Profile-scoped download registry. Owns transfers, cancellation, partial files and persisted state.</summary>
public sealed class DownloadManager
{
    private readonly HttpClient _http;
    private readonly string _root;
    private readonly string _statePath;
    private readonly string[] _approvedRoots;
    private readonly TimeSpan _readIdleTimeout;
    private readonly TimeSpan _headerTimeout;
    private readonly TimeSpan _maxTransferTime;
    private readonly long _maxUnknownBytes;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private const int MaximumManifestBytes = 16 * 1024 * 1024;
    private const int MaximumMetadataBytes = 8192;
    private const int MaximumEntries = 128;
    private const int MaximumIdLength = 256;
    private const int MaximumNameLength = 512;
    private const int MaximumPurposeLength = 512;
    private const int MaximumPublisherLength = 256;
    private const int MaximumLicenseLength = 2048;
    private const int MaximumDestinationLength = 4096;
    private const int MaximumSourceLength = 2048;
    private const int MaximumErrorLength = 2048;
    private const int MaximumDetailLength = 2048;
    private const long MaximumKnownBytes = 1024L * 1024 * 1024 * 1024;

    public DownloadManager(string profileDataRoot, HttpClient http, IEnumerable<string>? approvedOwnedRoots = null)
        : this(profileDataRoot, http, approvedOwnedRoots, TimeSpan.FromSeconds(60), TimeSpan.FromHours(4), 8L * 1024 * 1024 * 1024) { }

    internal DownloadManager(string profileDataRoot, HttpClient http, IEnumerable<string>? approvedOwnedRoots,
        TimeSpan readIdleTimeout, TimeSpan maxTransferTime, long maxUnknownBytes, TimeSpan? headerTimeout = null)
    {
        var profileRoot = Path.GetFullPath(profileDataRoot);
        _root = Path.Combine(profileRoot, "downloads");
        _statePath = Path.Combine(_root, "downloads.json");
        _approvedRoots = new[] { profileRoot }.Concat(approvedOwnedRoots ?? []).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _http = http;
        _readIdleTimeout = readIdleTimeout;
        _headerTimeout = headerTimeout ?? TimeSpan.FromSeconds(30);
        _maxTransferTime = maxTransferTime;
        _maxUnknownBytes = maxUnknownBytes;
        Directory.CreateDirectory(_root);
        Load();
    }

    public event Action? Changed;

    public IReadOnlyList<DownloadSnapshot> GetAll()
    {
        lock (_gate) return _entries.Values.Select(x => x.Snapshot).OrderByDescending(x => x.UpdatedAt).ToArray();
    }

    public bool UpdateGroupMetadata(string groupId, string title, string purpose)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(purpose) || title.Length > MaximumNameLength || purpose.Length > MaximumPurposeLength)
            throw new ArgumentException("Download group metadata is incomplete or invalid.");
        var safeTitle = SafeText(title, MaximumNameLength)!;
        var safePurpose = SafeText(purpose, MaximumPurposeLength)!;
        lock (_gate)
        {
            var members = _entries.Values.Where(entry => entry.Snapshot.Group?.Id == groupId).ToArray();
            if (members.Length == 0) return false;
            foreach (var entry in members)
            {
                var updated = entry.Snapshot.Group! with { Title = safeTitle, Purpose = safePurpose };
                entry.Snapshot = entry.Snapshot with { Group = updated };
                entry.Request = entry.Request with { Group = updated };
            }
            Persist();
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Starts one owned transfer and returns its live operation handle.</summary>
    public DownloadOperation Start(DownloadRequest request, CancellationToken cancellationToken = default, IProgress<long>? progress = null,
        Func<bool>? canContinue = null)
        => StartTransfer(request, cancellationToken, progress, canContinue, requiresOwnerAuthorization: canContinue is not null);

    private DownloadOperation StartTransfer(DownloadRequest request, CancellationToken cancellationToken, IProgress<long>? progress,
        Func<bool>? canContinue, bool requiresOwnerAuthorization)
    {
        Validate(request);
        lock (_gate)
        {
            if (_entries.TryGetValue(request.Id, out var existing) && IsActive(existing.Snapshot.State))
                throw new InvalidOperationException("A download with this ID is already active.");
            if (existing?.Snapshot.RequiresOwnerAuthorization == true && canContinue is null)
                throw new InvalidOperationException("This download must be restarted by its owning setup flow after authorization.");
            if (!_entries.ContainsKey(request.Id)) MakeRoom();
            var entry = new Entry(request);
            if (request.Group is { IsOwner: false } group && _entries.Values.Any(parent => parent.Snapshot.Group is { IsOwner: true } owner &&
                owner.Id == group.Id && parent.Snapshot.State == DownloadState.Installed))
                entry.Snapshot = entry.Snapshot with { ProtectedByInstall = true };
            entry.Progress = progress;
            entry.CanContinue = canContinue;
            entry.Snapshot = entry.Snapshot with { RequiresOwnerAuthorization = requiresOwnerAuthorization };
            _entries[request.Id] = entry;
            Persist();
            entry.IsPaused = false;
            entry.Snapshot = entry.Snapshot with { State = DownloadState.Queued, UpdatedAt = DateTimeOffset.UtcNow };
            var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            entry.Cancellation = linked;
            entry.Completion = RunAsync(entry, linked.Token);
            return new DownloadOperation(entry, linked);
        }
    }

    public bool Pause(string id)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out var entry) || entry.Snapshot.State != DownloadState.Downloading || entry.Cancellation is null) return false;
            entry.IsPaused = true;
            entry.Cancellation.Cancel();
            return true;
        }
    }

    public DownloadOperation ResumeAsync(string id, CancellationToken cancellationToken = default, Func<bool>? canContinue = null)
    {
        DownloadRequest request;
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out var entry) || entry.Snapshot.IsExternal || entry.Snapshot.RequiresOwnerAuthorization || entry.Snapshot.State is not (DownloadState.Paused or DownloadState.Cancelled or DownloadState.Failed) || !entry.Snapshot.Resumable)
                throw new InvalidOperationException("This download must be resumed by its owning setup flow after authorization.");
            request = entry.Request;
        }
        return StartTransfer(request, cancellationToken, null, canContinue, requiresOwnerAuthorization: false);
    }

    public DownloadOperation RetryAsync(string id, CancellationToken cancellationToken = default, Func<bool>? canContinue = null)
    {
        DownloadRequest request;
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out var entry) || entry.Snapshot.IsExternal || entry.Snapshot.RequiresOwnerAuthorization || entry.Snapshot.State is not (DownloadState.Paused or DownloadState.Cancelled or DownloadState.Failed))
                throw new InvalidOperationException("This download must be retried by its owning setup flow after authorization.");
            request = entry.Request;
        }
        return StartTransfer(request, cancellationToken, null, canContinue, requiresOwnerAuthorization: false);
    }

    public bool Cancel(string id)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out var entry) || entry.Cancellation is null ||
                !IsActive(entry.Snapshot.State)) return false;
            entry.Cancellation.Cancel();
            return true;
        }
    }

    public int CancelGroup(string groupId)
    {
        var ids = GetAll().Where(item => item.Group?.Id == groupId && item.CanCancel).Select(item => item.Id).ToArray();
        return ids.Count(Cancel);
    }

    public IReadOnlyList<DownloadOperation> RetryGroup(string groupId, Func<bool>? canContinue = null)
    {
        DownloadSnapshot[] retryable;
        lock (_gate)
        {
            retryable = _entries.Values.Select(entry => entry.Snapshot)
                .Where(item => item.Group?.Id == groupId && item.CanRetry).ToArray();
        }
        if (retryable.Any(item => item.RequiresOwnerAuthorization))
            throw new InvalidOperationException("This download group must be restarted by its owning setup flow after authorization.");
        return retryable.Select(item => RetryAsync(item.Id, canContinue: canContinue)).ToArray();
    }

    /// <summary>Deletes one ready download after explicit user choice, only from this manager's private downloads cache.</summary>
    public bool RemoveDownloadedFile(string id)
    {
        lock (_gate)
        {
            if (!CanRemoveDownloadedFileLocked(id, out var entry, out var target)) return false;
            try
            {
                EnsureSafePath(target);
                if (!File.Exists(target)) return false;
                File.Delete(target);
                entry.Snapshot = entry.Snapshot with { State = DownloadState.Removed, OwnsDownloadedFile = false,
                    Detail = "Downloaded file deleted by user.", UpdatedAt = DateTimeOffset.UtcNow };
                Persist();
                Changed?.Invoke();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
        }
    }

    public bool CanRemoveDownloadedFile(string id)
    {
        lock (_gate) return CanRemoveDownloadedFileLocked(id, out _, out _);
    }

    public bool CanRemoveDownloadedGroup(string groupId)
    {
        lock (_gate) return CanRemoveDownloadedGroupLocked(groupId, out _);
    }

    public bool RemoveDownloadedGroup(string groupId)
    {
        lock (_gate)
        {
            if (!CanRemoveDownloadedGroupLocked(groupId, out var files)) return false;
            var removedAny = false;
            var allRemoved = true;
            try
            {
                foreach (var entry in files)
                {
                    var target = Path.GetFullPath(entry.Snapshot.Destination);
                    EnsureSafePath(target);
                    if (!File.Exists(target)) { allRemoved = false; continue; }
                    try
                    {
                        File.Delete(target);
                        entry.Snapshot = entry.Snapshot with { State = DownloadState.Removed, OwnsDownloadedFile = false,
                            Detail = "Downloaded file deleted by user.", UpdatedAt = DateTimeOffset.UtcNow };
                        removedAny = true;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { allRemoved = false; }
                }
                Persist();
                if (removedAny) Changed?.Invoke();
                return allRemoved;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                try { Persist(); } catch (Exception persistEx) when (persistEx is IOException or UnauthorizedAccessException) { }
                if (removedAny) Changed?.Invoke();
                return false;
            }
        }
    }

    private bool CanRemoveDownloadedGroupLocked(string groupId, out Entry[] files)
    {
        files = [];
        var members = _entries.Values.Where(entry => entry.Snapshot.Group?.Id == groupId).ToArray();
        var owner = members.FirstOrDefault(entry => entry.Snapshot.Group?.IsOwner == true);
        if (members.Length == 0 || owner is not null && (IsActive(owner.Snapshot.State) || owner.Snapshot.State == DownloadState.Installed)) return false;
        files = members.Where(entry => entry.Snapshot.Group?.IsOwner != true).ToArray();
        return files.Length > 0 && files.All(entry => CanRemoveDownloadedFileLocked(entry.Request.Id, out _, out _));
    }

    private bool CanRemoveDownloadedFileLocked(string id, out Entry entry, out string target)
    {
        entry = null!;
        target = "";
        if (!_entries.TryGetValue(id, out entry!) || entry.Snapshot.State != DownloadState.Ready || entry.Snapshot.IsExternal ||
            !entry.Snapshot.OwnsDownloadedFile || entry.Snapshot.ProtectedByInstall) return false;
        try
        {
            target = Path.GetFullPath(entry.Snapshot.Destination);
            if (!IsUnder(target, _root)) return false;
            if (target.Equals(_statePath, StringComparison.OrdinalIgnoreCase) || target.Equals(_statePath + ".tmp", StringComparison.OrdinalIgnoreCase)) return false;
            if (!File.Exists(target)) return false;
            EnsureSafePath(target);
            if (entry.Snapshot.Group is { } group && _entries.Values.Any(other => other.Snapshot.Group is { IsOwner: true } owner &&
                owner.Id == group.Id && (IsActive(other.Snapshot.State) || other.Snapshot.State == DownloadState.Installed))) return false;
            var selectedEntry = entry;
            var selectedTarget = target;
            return !_entries.Values.Any(other => !ReferenceEquals(other, selectedEntry) &&
                string.Equals(Path.GetFullPath(other.Snapshot.Destination), selectedTarget, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>Removes only terminal history. Download files are never removed here.</summary>
    public bool RemoveHistory(string id)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out var entry) || IsActive(entry.Snapshot.State)) return false;
            var target = Path.GetFullPath(entry.Snapshot.Destination);
            if (File.Exists(target) && _entries.Values.Any(other => !ReferenceEquals(other, entry) &&
                string.Equals(Path.GetFullPath(other.Snapshot.Destination), target, StringComparison.OrdinalIgnoreCase))) return false;
            if (entry.Snapshot.Group is { IsOwner: true } group && _entries.Values.Any(other => other.Snapshot.Group is { IsOwner: false } child && child.Id == group.Id)) return false;
            _entries.Remove(id);
            Persist();
            return true;
        }
    }

    private void MakeRoom()
    {
        while (_entries.Count >= MaximumEntries)
        {
            var stale = _entries.Values.Where(entry => !IsActive(entry.Snapshot.State))
                .OrderBy(entry => entry.Snapshot.UpdatedAt).FirstOrDefault();
            if (stale is null) throw new InvalidOperationException("Download history is full while all entries are active.");
            _entries.Remove(stale.Request.Id);
        }
    }

    /// <summary>Registers an install step driven by an external process. Its byte progress stays unknown.</summary>
    public ExternalDownloadOperation RegisterExternalOperation(string id, string name, string purpose, string publisher,
        Uri source, string? license, string destination, CancellationToken cancellationToken = default, DownloadGroup? group = null)
    {
        var request = new DownloadRequest(id, name, purpose, publisher, source, license, null, destination, Group: group);
        Validate(request);
        ExternalDownloadOperation operation;
        lock (_gate)
        {
            if (_entries.TryGetValue(id, out var prior) && IsActive(prior.Snapshot.State))
                throw new InvalidOperationException("An operation with this ID is already active.");
            if (!_entries.ContainsKey(id)) MakeRoom();
            var entry = new Entry(request) { IsExternal = true, Cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) };
            entry.Snapshot = entry.Snapshot with { State = DownloadState.Installing, IsExternal = true, Resumable = false, UpdatedAt = DateTimeOffset.UtcNow };
            _entries[id] = entry;
            Persist();
            operation = new ExternalDownloadOperation(this, entry, entry.Cancellation);
        }
        Changed?.Invoke();
        return operation;
    }

    private async Task RunAsync(Entry entry, CancellationToken token)
    {
        var callerToken = token;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_maxTransferTime);
        token = deadline.Token;
        var request = entry.Request;
        var target = Path.GetFullPath(request.Destination);
        var partial = target + ".partial";
        var metadata = partial + ".json";
        try
        {
            token.ThrowIfCancellationRequested();
            if (entry.CanContinue is not null && !entry.CanContinue()) throw new InvalidOperationException("Download permission was withdrawn.");
            if (!_approvedRoots.Any(root => IsUnder(target, root))) throw new IOException("Destination is outside approved profile-owned storage.");
            EnsureSafePath(target);
            EnsureSafePath(partial);
            EnsureSafePath(metadata);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(target) && request.ExpectedSha256 is { } cachedHash)
            {
                var actual = await HashAsync(target, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (entry.CanContinue is not null && !entry.CanContinue()) throw new InvalidOperationException("Download permission was withdrawn.");
                if (actual.Equals(cachedHash, StringComparison.OrdinalIgnoreCase)) { Update(entry, DownloadState.Ready, new FileInfo(target).Length, null, resumable: false); return; }
            }

            var offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            var prior = ReadMetadata(metadata);
            var canResumePinned = offset > 0 && request.ExpectedSha256 is { Length: 64 } && prior?.Source == request.Source.AbsoluteUri;
            var validator = prior?.Source == request.Source.AbsoluteUri ? prior.Validator : null;
            var canResumeValidator = offset > 0 && validator is not null;
            if (offset > 0 && !canResumePinned && !canResumeValidator) { File.Delete(partial); TryDelete(metadata); offset = 0; }

            using var message = new HttpRequestMessage(HttpMethod.Get, request.Source);
            if (request.Source.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("Downloads require HTTPS.");
            if (offset > 0)
            {
                message.Headers.Range = new RangeHeaderValue(offset, null);
                if (validator is { Kind: "etag" }) message.Headers.IfRange = new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(validator.Value));
                else if (validator is { Kind: "date" }) message.Headers.IfRange = new RangeConditionHeaderValue(DateTimeOffset.Parse(validator.Value));
            }
            using var headerDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            headerDeadline.CancelAfter(_headerTimeout);
            HttpResponseMessage received;
            try { received = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, headerDeadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && headerDeadline.IsCancellationRequested)
            { throw new TimeoutException("Download source did not send response headers before the deadline."); }
            headerDeadline.CancelAfter(Timeout.InfiniteTimeSpan);
            using var response = received;
            var effectiveUri = response.RequestMessage?.RequestUri ?? request.Source;
            if (effectiveUri.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("Download was redirected to an insecure address.");
            var append = offset > 0 && response.StatusCode == HttpStatusCode.PartialContent &&
                response.Content.Headers.ContentRange is { From: { } from } && from == offset &&
                (request.ExpectedSha256 is { Length: 64 } || MatchesValidator(response, validator));
            if (offset > 0 && !append)
            {
                // The remote object changed or ignored Range. Restart only this operation's partial file.
                File.Delete(partial); TryDelete(metadata); offset = 0;
            }
            if (offset == 0 && response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent)) response.EnsureSuccessStatusCode();
            if (offset == 0 && response.StatusCode == HttpStatusCode.PartialContent)
            {
                if (response.Content.Headers.ContentRange?.From != 0) throw new InvalidDataException("Server returned an invalid byte range.");
            }
            var responseValidator = GetValidator(response);
            var totalBytes = response.Content.Headers.ContentRange?.Length ??
                (response.StatusCode == HttpStatusCode.PartialContent ? request.ExpectedBytes : response.Content.Headers.ContentLength ?? request.ExpectedBytes);
            var byteLimit = request.ExpectedBytes ?? _maxUnknownBytes;
            if (totalBytes is long declared && declared > byteLimit) throw new InvalidDataException("Download exceeds the configured byte limit.");
            if (request.ExpectedBytes is long approved && totalBytes is long actualTotal && approved != actualTotal)
                throw new InvalidDataException("Server-declared size differs from the published size.");
            CheckAvailableSpace(target, Math.Max(0, (request.ExpectedBytes ?? 128L * 1024 * 1024) - offset));
            lock (_gate) { entry.Snapshot = entry.Snapshot with { ObservedTotalBytes = totalBytes }; Persist(); }
            SaveMetadata(metadata, new PartialMetadata(request.Source.AbsoluteUri, responseValidator));
            Update(entry, DownloadState.Downloading, offset, null, resumable: request.ExpectedSha256 is { Length: 64 } || responseValidator is not null);

            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var output = new FileStream(partial, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            var buffer = new byte[81920]; var stopwatch = Stopwatch.StartNew(); long bytes = offset; long sampleBytes = bytes; var sampleTime = stopwatch.Elapsed;
            var lastRate = entry.Snapshot.BytesPerSecond;
            var lastSpaceCheck = bytes;
            while (true)
            {
                int count;
                using (var idle = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    idle.CancelAfter(_readIdleTimeout);
                    try { count = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested && idle.IsCancellationRequested)
                    { throw new TimeoutException("Download stopped receiving data for too long."); }
                }
                if (count == 0) break;
                if (entry.CanContinue is not null && !entry.CanContinue()) throw new InvalidOperationException("Download permission was withdrawn.");
                var nextBytes = checked(bytes + count);
                if (nextBytes > byteLimit) throw new InvalidDataException("Download exceeds the configured byte limit.");
                if (request.ExpectedBytes is long maximum && nextBytes > maximum) throw new InvalidDataException("Download exceeds the published size.");
                if (nextBytes - lastSpaceCheck >= 1024 * 1024) { CheckAvailableSpace(target, count); lastSpaceCheck = nextBytes; }
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                bytes = nextBytes;
                TimeSpan? eta = null;
                if (stopwatch.Elapsed - sampleTime >= TimeSpan.FromSeconds(2))
                {
                    lastRate = (bytes - sampleBytes) / (stopwatch.Elapsed - sampleTime).TotalSeconds;
                    sampleBytes = bytes; sampleTime = stopwatch.Elapsed;
                }
                if (totalBytes is > 0 && lastRate is > 0) eta = TimeSpan.FromSeconds(Math.Max(0, totalBytes.Value - bytes) / lastRate.Value);
                Update(entry, DownloadState.Downloading, bytes, null, request.ExpectedSha256 is { Length: 64 } || responseValidator is not null, lastRate, eta, progressOnly: true);
            }
            await output.FlushAsync(token).ConfigureAwait(false);
            await output.DisposeAsync().ConfigureAwait(false);
            if (request.ExpectedBytes is long expected && bytes != expected) throw new InvalidDataException("Downloaded byte count differs from the published size.");
            if (totalBytes is long total && bytes != total) throw new InvalidDataException("Download ended before the server's declared size.");
            Update(entry, DownloadState.Verifying, bytes, null, false);
            if (request.ExpectedSha256 is { Length: > 0 } hash)
            {
                var actual = await HashAsync(partial, token).ConfigureAwait(false);
                if (!actual.Equals(hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SHA-256 verification failed.");
            }
            token.ThrowIfCancellationRequested();
            File.Move(partial, target, true);
            TryDelete(metadata);
            Update(entry, DownloadState.Ready, bytes, null, false, ownsDownloadedFile: true);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            var paused = entry.IsPaused;
            Update(entry, paused ? DownloadState.Paused : DownloadState.Cancelled, File.Exists(partial) ? new FileInfo(partial).Length : 0, null, CanResumePartial(partial, metadata, request));
            if (!paused) throw;
        }
        catch (OperationCanceledException)
        {
            Update(entry, DownloadState.Failed, File.Exists(partial) ? new FileInfo(partial).Length : 0, "Transfer exceeded its maximum duration.", CanResumePartial(partial, metadata, request));
            throw new TimeoutException("Transfer exceeded its maximum duration.");
        }
        catch (Exception ex) { Update(entry, DownloadState.Failed, File.Exists(partial) ? new FileInfo(partial).Length : 0, ex.Message, CanResumePartial(partial, metadata, request)); throw; }
    }

    private void Update(Entry entry, DownloadState state, long bytes, string? error, bool resumable, double? rate = null, TimeSpan? eta = null,
        string? detail = null, bool progressOnly = false, bool ownsDownloadedFile = false)
    {
        var notify = false;
        lock (_gate)
        {
            var previousState = entry.Snapshot.State;
            if (progressOnly && !IsActive(previousState)) return;
            var now = DateTimeOffset.UtcNow;
            entry.Snapshot = entry.Snapshot with { State = state, BytesReceived = bytes,
                BytesPerSecond = rate, Eta = eta, Resumable = resumable,
                Error = error is null ? null : SafeText(error, MaximumErrorLength),
                Detail = detail is null ? null : SafeText(detail, MaximumDetailLength),
                OwnsDownloadedFile = ownsDownloadedFile || entry.Snapshot.OwnsDownloadedFile, UpdatedAt = now };
            var terminal = state is DownloadState.Ready or DownloadState.Installed or DownloadState.Failed or DownloadState.Cancelled or DownloadState.Paused;
            var stateChanged = previousState != state;
            if (terminal || stateChanged || now - entry.LastPersisted >= TimeSpan.FromSeconds(1))
            {
                try { Persist(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                entry.LastPersisted = now;
            }
            if (!progressOnly || terminal || stateChanged || now - entry.LastNotified >= TimeSpan.FromMilliseconds(250))
            {
                entry.LastNotified = now;
                notify = true;
            }
        }
        if (notify) { Changed?.Invoke(); entry.Progress?.Report(bytes); }
    }

    public static bool IsActive(DownloadState state) => state is DownloadState.Queued or DownloadState.Downloading or DownloadState.Verifying or DownloadState.Installing or DownloadState.Activating;

    private static bool CanResumePartial(string partial, string metadata, DownloadRequest request) =>
        File.Exists(partial) && new FileInfo(partial).Length > 0 &&
        (request.ExpectedSha256 is { Length: 64 } || ReadMetadata(metadata)?.Validator is { Kind: "etag" });

    internal static bool HasPinnedPartial(string target, Uri source, long maxBytes)
    {
        try
        {
            var partial = new FileInfo(target + ".partial");
            var metadata = target + ".partial.json";
            if (!partial.Exists || partial.Length <= 0 || partial.Length > maxBytes) return false;
            EnsureSafePath(partial.FullName);
            EnsureSafePath(metadata);
            return ReadMetadata(metadata)?.Source == source.AbsoluteUri;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static void CheckAvailableSpace(string target, long required)
    {
        var root = Path.GetPathRoot(target);
        if (string.IsNullOrEmpty(root)) return;
        try
        {
            var drive = new DriveInfo(root);
            if (drive.IsReady && drive.AvailableFreeSpace < required) throw new IOException("Insufficient free space for this download.");
        }
        catch (ArgumentException) { }
    }

    private static bool MatchesValidator(HttpResponseMessage response, PartialValidator? validator) => validator switch
    {
        { Kind: "etag" } => response.Headers.ETag?.ToString() == validator.Value,
        _ => false
    };

    private static PartialValidator? GetValidator(HttpResponseMessage response)
    {
        if (response.Headers.ETag is { IsWeak: false } tag && tag.ToString().Length <= 256) return new("etag", tag.ToString());
        return null;
    }

    private static async Task<string> HashAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)).ToLowerInvariant();
    }

    private static void Validate(DownloadRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Id) || string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Purpose) ||
            string.IsNullOrWhiteSpace(request.Publisher) || string.IsNullOrWhiteSpace(request.Destination) || request.Source is null || !request.Source.IsAbsoluteUri ||
            request.Id.Length > MaximumIdLength || request.Name.Length > MaximumNameLength || request.Purpose.Length > MaximumPurposeLength ||
            request.Publisher.Length > MaximumPublisherLength || request.License?.Length > MaximumLicenseLength ||
            request.Destination.Length > MaximumDestinationLength || request.Source.AbsoluteUri.Length > MaximumSourceLength ||
            request.Group is { } group && (string.IsNullOrWhiteSpace(group.Id) || string.IsNullOrWhiteSpace(group.Title) || string.IsNullOrWhiteSpace(group.Purpose) ||
                group.Id.Length > MaximumIdLength || group.Title.Length > MaximumNameLength || group.Purpose.Length > MaximumPurposeLength) ||
            !IsSafeSource(request.Source) || request.ExpectedBytes is <= 0 or > MaximumKnownBytes ||
            request.ExpectedSha256 is { Length: > 0 } hash && (hash.Length != 64 || !hash.All(Uri.IsHexDigit)))
            throw new ArgumentException("Download metadata is incomplete or invalid.", nameof(request));
    }

    private static bool IsSafeSource(Uri source) => source.Scheme == Uri.UriSchemeHttps && source.UserInfo.Length == 0 && source.Query.Length == 0 && source.Fragment.Length == 0;

    private static DownloadGroup? SafeGroup(DownloadGroup? group) => group is null ? null : group with
    {
        Id = SafeText(group.Id, MaximumIdLength)!,
        Title = SafeText(group.Title, MaximumNameLength)!,
        Purpose = SafeText(group.Purpose, MaximumPurposeLength)!,
    };

    private static string? SafeText(string? value, int maximumLength)
    {
        if (value is null) return null;
        var safe = Redactor.ForSharing(value);
        safe = Regex.Replace(safe, @"(?i)https?://[^\s<>""']+", "[URL]");
        safe = Regex.Replace(safe, @"(?i)([?&][^=&#\s]+)=([^&#\s]*)", "$1[REDACTED]");
        safe = new string(safe.Where(ch => !char.IsControl(ch) || ch is '\r' or '\n' or '\t').ToArray());
        return safe.Length <= maximumLength ? safe : safe[..maximumLength];
    }

    internal static void EnsureSafePath(string target)
    {
        for (var item = target; !string.IsNullOrEmpty(item); item = Path.GetDirectoryName(item))
            if ((File.Exists(item) || Directory.Exists(item)) && (File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Download paths cannot contain links or junctions.");
    }
    /// <summary>Windows paths ignore case; elsewhere a directory differing only by case is a different directory.</summary>
    internal static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IsUnder(string path, string root) => IsUnder(path, root, PathComparison);

    internal static bool IsUnder(string path, string root, StringComparison comparison)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullPath = Path.GetFullPath(path);
        return fullPath.Equals(fullRoot, comparison) || fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison);
    }

    private static PartialMetadata? ReadMetadata(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var metadata = JsonSerializer.Deserialize<PartialMetadata>(ReadBoundedText(path, MaximumMetadataBytes));
            if (metadata is null || string.IsNullOrWhiteSpace(metadata.Source) || metadata.Source.Length > MaximumSourceLength ||
                !Uri.TryCreate(metadata.Source, UriKind.Absolute, out var source) || !IsSafeSource(source)) return null;
            if (metadata.Validator is { } validator)
            {
                if (validator.Kind != "etag" || string.IsNullOrEmpty(validator.Value) || validator.Value.Length > 256 ||
                    !EntityTagHeaderValue.TryParse(validator.Value, out var tag) || tag.IsWeak) return null;
            }
            return metadata;
        }
        catch (Exception ex) when (ex is IOException or JsonException or ArgumentException) { return null; }
    }

    private static string ReadBoundedText(string path, int maximumBytes)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > maximumBytes) throw new InvalidDataException("Persisted download metadata exceeds its size limit.");
        using var output = new MemoryStream((int)Math.Min(input.Length, maximumBytes));
        var buffer = new byte[8192];
        while (true)
        {
            var count = input.Read(buffer, 0, buffer.Length);
            if (count == 0) break;
            if (output.Length + count > maximumBytes) throw new InvalidDataException("Persisted download metadata exceeds its size limit.");
            output.Write(buffer, 0, count);
        }
        return new UTF8Encoding(false, true).GetString(output.ToArray());
    }
    private static void SaveMetadata(string path, PartialMetadata value) => Trex.Core.Platform.OwnerOnly.WriteAllText(path, JsonSerializer.Serialize(value));
    private static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } }

    private void Load()
    {
        try
        {
            if (!File.Exists(_statePath)) return;
            var snapshots = JsonSerializer.Deserialize<DownloadSnapshot?[]>(ReadBoundedText(_statePath, MaximumManifestBytes)) ?? [];
            foreach (var snapshot in snapshots.Where(snapshot => snapshot is not null).Cast<DownloadSnapshot>().OrderByDescending(snapshot => snapshot.UpdatedAt).Take(MaximumEntries))
            {
                try
                {
                    if (!Enum.IsDefined(snapshot.State) || snapshot.BytesReceived < 0 || snapshot.BytesReceived > (snapshot.ExpectedBytes ?? _maxUnknownBytes) ||
                        snapshot.ObservedTotalBytes is < 0 or > MaximumKnownBytes ||
                        snapshot.Error?.Length > MaximumErrorLength || snapshot.Detail?.Length > MaximumDetailLength) continue;
                    if (string.IsNullOrWhiteSpace(snapshot.Source)) continue;
                    var request = new DownloadRequest(snapshot.Id, snapshot.Name, snapshot.Purpose, snapshot.Publisher, new Uri(snapshot.Source), snapshot.License,
                        snapshot.ExpectedBytes, snapshot.Destination, snapshot.ExpectedSha256, snapshot.Group);
                    Validate(request);
                    if (!snapshot.IsExternal)
                    {
                        if (!_approvedRoots.Any(root => IsUnder(snapshot.Destination, root))) continue;
                        EnsureSafePath(snapshot.Destination);
                    }
                    if (_entries.ContainsKey(request.Id)) continue;
                    var state = IsActive(snapshot.State) ? DownloadState.Cancelled : snapshot.State;
                    var safeSnapshot = snapshot with { State = state, BytesPerSecond = null, Eta = null,
                        Error = snapshot.Error is null ? null : SafeText(snapshot.Error, MaximumErrorLength),
                        Detail = snapshot.Detail is null ? null : SafeText(snapshot.Detail, MaximumDetailLength),
                        Group = SafeGroup(snapshot.Group) };
                    var entry = new Entry(request) { Snapshot = safeSnapshot };
                    _entries[entry.Request.Id] = entry;
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or UriFormatException or NotSupportedException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UriFormatException or ArgumentException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException) { }
    }

    private void Persist()
    {
        var temp = _statePath + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(_entries.Values.Select(x => x.Snapshot).ToArray(), JsonOptions);
        if (bytes.Length > MaximumManifestBytes) throw new InvalidDataException("Download history exceeds its size limit.");
        Trex.Core.Platform.OwnerOnly.WriteAllBytes(temp, bytes);
        File.Move(temp, _statePath, true);
    }

    internal sealed class Entry(DownloadRequest request)
    {
        public DownloadRequest Request { get; set; } = request;
        public DownloadSnapshot Snapshot { get; set; } = new(request.Id, SafeText(request.Name, MaximumNameLength)!, SafeText(request.Purpose, MaximumPurposeLength)!, SafeText(request.Publisher, MaximumPublisherLength)!,
            request.Source.AbsoluteUri, SafeText(request.License, MaximumLicenseLength), request.ExpectedBytes, request.Destination, request.ExpectedSha256,
            DownloadState.Queued, 0, null, null, null, DateTimeOffset.UtcNow, false) { Group = SafeGroup(request.Group) };
        public CancellationTokenSource? Cancellation;
        public Task? Completion;
        public bool IsExternal;
        public bool IsPaused;
        public IProgress<long>? Progress;
        public Func<bool>? CanContinue;
        public DateTimeOffset LastPersisted;
        public DateTimeOffset LastNotified;

    }

    private sealed record PartialMetadata(string Source, PartialValidator? Validator);
    private sealed record PartialValidator(string Kind, string Value);

    public sealed class DownloadOperation
    {
        private readonly Entry _entry; private readonly CancellationTokenSource _cancellation;
        internal DownloadOperation(Entry entry, CancellationTokenSource cancellation) { _entry = entry; _cancellation = cancellation; }
        public DownloadSnapshot Snapshot => _entry.Snapshot;
        public Task Completion => _entry.Completion!;
        public void Cancel() => _cancellation.Cancel();
    }

    public sealed class ExternalDownloadOperation
    {
        private readonly DownloadManager _manager; private readonly Entry _entry; private readonly CancellationTokenSource _cancellation;
        internal ExternalDownloadOperation(DownloadManager manager, Entry entry, CancellationTokenSource cancellation) { _manager = manager; _entry = entry; _cancellation = cancellation; }
        public DownloadSnapshot Snapshot => _entry.Snapshot;
        public CancellationToken CancellationToken => _cancellation.Token;
        public void ReportProgress(string detail) => _manager.Update(_entry, DownloadState.Installing, 0, null, false, detail: detail, progressOnly: true);
        public void ReportVerification(string detail) => _manager.Update(_entry, DownloadState.Verifying, 0, null, false, detail: detail, progressOnly: true);
        public void ReportActivation(string detail) => _manager.Update(_entry, DownloadState.Activating, 0, null, false, detail: detail, progressOnly: true);
        /// <summary>Real byte progress, for an operation whose files can be seen growing.</summary>
        public void ReportBytes(long bytes, long? total, double? rate, TimeSpan? eta)
        {
            _entry.Snapshot = _entry.Snapshot with { ObservedTotalBytes = total ?? _entry.Snapshot.ObservedTotalBytes };
            _manager.Update(_entry, DownloadState.Downloading, bytes, null, false, rate, eta, progressOnly: true);
        }
        /// <summary>Ends a followed download and keeps how much of it arrived.</summary>
        public void Finish(DownloadState state, long bytes, string? error = null) { _manager.Update(_entry, state, bytes, error, false); _cancellation.Dispose(); }
        public void Complete(bool installed) { _manager.CompleteExternal(_entry, installed); _cancellation.Dispose(); }
        public void Fail(string error) { _manager.Update(_entry, DownloadState.Failed, 0, error, false); _cancellation.Dispose(); }
        public void Cancelled() { _manager.Update(_entry, DownloadState.Cancelled, 0, null, false); _cancellation.Dispose(); }
        public void Cancel() => _cancellation.Cancel();
    }

    private void CompleteExternal(Entry entry, bool installed)
    {
        if (installed && entry.Snapshot.Group is { IsOwner: true } group)
        {
            lock (_gate)
            {
                foreach (var child in _entries.Values.Where(candidate => candidate.Snapshot.Group is { IsOwner: false } childGroup && childGroup.Id == group.Id))
                    child.Snapshot = child.Snapshot with { ProtectedByInstall = true };
                try { Persist(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        Update(entry, installed ? DownloadState.Installed : DownloadState.Ready, 0, null, false);
    }
}
