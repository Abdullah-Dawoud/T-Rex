namespace Trex.Core.Integrations;

public enum InstallJobState { Installing, Succeeded, Failed, Cancelled }

/// <summary>One tool installation: what it runs, its live output, and how it ended. It is the record the Tools cards and the Downloads page both show.</summary>
public sealed class InstallJob
{
    private readonly object _gate = new();
    private readonly List<string> _lines = [];

    internal InstallJob(string id, string name, string command)
    {
        Id = id; Name = name; Command = command; StartedAt = DateTimeOffset.UtcNow;
    }

    public string Id { get; }
    public string Name { get; }
    public string Command { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset? FinishedAt { get; internal set; }
    public InstallJobState State { get; internal set; } = InstallJobState.Installing;
    public string Message { get; internal set; } = "Starting…";
    public bool Active => State == InstallJobState.Installing;
    internal CancellationTokenSource Cancellation { get; } = new();

    public IReadOnlyList<string> Lines() { lock (_gate) return _lines.ToArray(); }
    public string LastLine() { lock (_gate) return _lines.Count > 0 ? _lines[^1] : ""; }
    internal void Add(string line)
    {
        lock (_gate)
        {
            _lines.Add(line.Length > 400 ? line[..400] : line);
            if (_lines.Count > 300) _lines.RemoveRange(0, _lines.Count - 300);
        }
    }
}

/// <summary>
/// Installations started from Tools. A job exists the moment the user clicks Install, so every screen can show it at once:
/// the card turns to Installing with a Cancel action, and the Downloads page lists the live output. The newest job per tool is kept
/// until the app closes, so a failure stays visible with its log.
/// </summary>
public sealed class InstallJobs
{
    private readonly object _gate = new();
    private readonly Dictionary<string, InstallJob> _jobs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised on any thread when a job starts, prints a line or ends.</summary>
    public event Action? Changed;

    /// <summary>Starts a job, or returns null when that tool is already installing.</summary>
    public InstallJob? Start(string id, string name, string command)
    {
        InstallJob job;
        lock (_gate)
        {
            if (_jobs.TryGetValue(id, out var existing) && existing.Active) return null;
            job = _jobs[id] = new InstallJob(id, name, command);
        }
        Changed?.Invoke();
        return job;
    }

    public void Append(InstallJob job, string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        job.Add(line); job.Message = line.Length > 200 ? line[..200] : line;
        Changed?.Invoke();
    }

    public void Finish(InstallJob job, InstallJobState state, string message)
    {
        job.State = state; job.Message = message; job.FinishedAt = DateTimeOffset.UtcNow;
        Changed?.Invoke();
    }

    public InstallJob? Get(string id) { lock (_gate) return _jobs.GetValueOrDefault(id); }

    /// <summary>Active jobs first, then the most recently finished.</summary>
    public IReadOnlyList<InstallJob> All() { lock (_gate) return _jobs.Values.OrderByDescending(job => job.Active).ThenByDescending(job => job.FinishedAt ?? job.StartedAt).ToArray(); }

    public int ActiveCount { get { lock (_gate) return _jobs.Values.Count(job => job.Active); } }
    public int FailedCount { get { lock (_gate) return _jobs.Values.Count(job => job.State == InstallJobState.Failed); } }

    public bool Cancel(string id)
    {
        var job = Get(id);
        if (job is not { Active: true }) return false;
        try { job.Cancellation.Cancel(); } catch (ObjectDisposedException) { }
        return true;
    }

    /// <summary>Removes a finished job from the list (for example after the user dismisses a failure).</summary>
    public void Dismiss(string id)
    {
        lock (_gate) { if (_jobs.TryGetValue(id, out var job) && !job.Active) _jobs.Remove(id); }
        Changed?.Invoke();
    }
}
