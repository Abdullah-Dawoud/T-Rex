namespace Trex.Core.Spino;

/// <summary>
/// What waits for the person's yes. A model may only ask: the thing counts as agreed once the person has spoken after it was put to them,
/// and only that very thing. The check is here and not in the model's hands, so nothing read on a page or in a result can agree for them.
/// </summary>
public sealed class SpinoConsent
{
    private readonly object _gate = new();
    private string _asked = "";
    private bool _answered;

    /// <summary>The model is about to ask the person for this.</summary>
    public void Ask(string what) { lock (_gate) { _asked = what; _answered = false; } }

    /// <summary>The person said something.</summary>
    public void PersonSpoke() { lock (_gate) _answered = _asked.Length > 0; }

    /// <summary>Whether the person has answered since exactly this was asked. It counts once.</summary>
    public bool Take(string what)
    {
        lock (_gate)
        {
            if (!_answered || _asked != what) return false;
            (_asked, _answered) = ("", false);
            return true;
        }
    }
}
