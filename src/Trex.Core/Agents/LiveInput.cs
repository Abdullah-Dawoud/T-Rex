namespace Trex.Core.Agents;

/// <summary>
/// Messages the person sends while agents work. An adapter that can take input during a call attaches here for as long as the call
/// accepts it; an agent that cannot takes the message with its next step instead.
/// </summary>
public sealed class LiveInput
{
    private readonly List<Action<string>> _listeners = [];

    public IDisposable Attach(Action<string> write)
    {
        lock (_listeners) _listeners.Add(write);
        return new Detach(() => { lock (_listeners) _listeners.Remove(write); });
    }

    /// <summary>Delivers to every running call that takes input. Returns how many received it.</summary>
    public int Post(string message)
    {
        var delivered = 0;
        lock (_listeners)
            foreach (var write in _listeners)
                try { write(message); delivered++; }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        return delivered;
    }

    private sealed class Detach(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
