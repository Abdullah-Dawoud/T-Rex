namespace Trex.Core.Agents;

/// <summary>One verified-execution fact for an agent, provider and model on this machine.</summary>
public sealed class ExecutionRecord
{
    public string Agent { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    public bool Read { get; set; }
    public bool Write { get; set; }
    public DateTimeOffset VerifiedAt { get; set; }
}

/// <summary>
/// Remembers which agent and model combinations completed a real run. Evidence only grows from
/// observed successful runs, never from a connection check, so it survives sessions and UI refreshes.
/// </summary>
public sealed class ExecutionLedger(string path)
{
    private readonly object _gate = new();
    private List<ExecutionRecord>? _records;

    private List<ExecutionRecord> Load()
    {
        if (_records is not null) return _records;
        try
        {
            _records = File.Exists(path)
                ? System.Text.Json.JsonSerializer.Deserialize<List<ExecutionRecord>>(File.ReadAllText(path), Json.Options) ?? []
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { _records = []; }
        return _records;
    }

    private static bool Same(ExecutionRecord record, string agent, string provider, string model) =>
        record.Agent.Equals(agent, StringComparison.OrdinalIgnoreCase)
        && record.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase)
        && record.Model.Equals(model, StringComparison.Ordinal);

    public (bool Read, bool Write) Get(string agent, string provider, string? model)
    {
        lock (_gate)
        {
            var record = Load().FirstOrDefault(item => Same(item, agent, provider, model ?? ""));
            return record is null ? (false, false) : (record.Read, record.Write);
        }
    }

    /// <summary>Merges new evidence. Returns true when the stored evidence grew.</summary>
    public bool Record(string agent, string provider, string? model, bool read, bool write)
    {
        if (!read && !write) return false;
        lock (_gate)
        {
            var records = Load();
            var record = records.FirstOrDefault(item => Same(item, agent, provider, model ?? ""));
            if (record is null) records.Add(record = new ExecutionRecord { Agent = agent, Provider = provider, Model = model ?? "" });
            else if ((!read || record.Read) && (!write || record.Write)) return false;
            record.Read |= read;
            record.Write |= write;
            record.VerifiedAt = DateTimeOffset.UtcNow;
            try { Json.WriteFile(path, records); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return true;
        }
    }
}
