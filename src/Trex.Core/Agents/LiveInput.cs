namespace Trex.Core.Agents;

/// <summary>
/// Messages the person sends while agents work. An adapter that can take input during a call attaches here for as long as the call
/// accepts it; an agent that cannot takes the message with its next step instead.
/// </summary>
public sealed class LiveInput
{
    private readonly List<Action<string>> _listeners = [];

    /// <summary>Hands over the messages no agent has read yet. An agent whose program takes no input gets them with its next tool answer.</summary>
    public Func<string>? Waiting { get; init; }

    /// <summary>The unread messages as an agent is told them, or empty.</summary>
    public string Take() => Waiting?.Invoke() is { Length: > 0 } text ? Told(text) : "";

    /// <summary>How a message from the person is put to an agent in the middle of its work.</summary>
    public static string Told(string message) =>
        "From the person, while you work. The work goes on, and a short reply in passing reaches them right away; the final answer keeps the form asked for above.\n" + message;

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
