using Trex.Core.Settings;

namespace Trex.Core.Installs;

/// <summary>The user's answer to "may T-Rex download programs and skills on its own?". Stored in settings; survives updates.</summary>
public enum AutoDownloadSetting { NotDecided, Allowed, NotAllowed }

/// <summary>What T-Rex is about to download or install, shown in the one-time question.</summary>
public sealed record DownloadItem(string Name, string Source = "", long? Bytes = null, string Destination = "");

/// <summary>
/// One permission for every automatic download or install (production programs such as Blender, skills, catalog items, runtimes, models,
/// MCP servers, and installs an agent or the control bridge asks for). It is about downloading only: using something that is already
/// installed never asks and never waits.
/// <para>
/// Not decided: the first download asks one question in the chat (Allow or Continue without), and the answer is stored.
/// Allowed: downloads proceed with no further question. Not allowed: nothing is downloaded; the work continues with what is installed.
/// Full Access does not grant downloads by itself. The pinned-source, content-hash and audit checks of each installer still apply.
/// An install the user starts by hand (an Install button in Settings, Skills or Connections) is the user's own choice and is not gated here.
/// </para>
/// </summary>
public sealed class DownloadConsent(Func<TrexSettings> settings, Action<TrexSettings> save)
{
    public const string SettingName = "Auto team may download programs and skills on its own";
    public const string Question = "Do you want me to download resources, programs or skills into the T-Rex environment or onto your laptop and use them, or continue without?";
    public const string Explanation = "When on, T-Rex may download and install what the work needs (programs such as Blender, skills, catalog tools, runtimes and models) "
        + "into the T-Rex environment or onto this computer, without asking each time. Sources stay pinned and verified. When off, nothing is downloaded and agents use what is already installed. "
        + "This setting never limits tools that are already installed, and it does not turn on Full Access. You can change it at any time.";

    private readonly SemaphoreSlim _asking = new(1, 1);

    public AutoDownloadSetting State => settings().AutoDownloads;

    /// <summary>Message when a download was not made because downloads are not allowed.</summary>
    public static string NotAllowedMessage(string name) =>
        $"{name} was not downloaded: downloads are not allowed. Turn on \"{SettingName}\" in Settings to allow them. Tools that are already installed still work.";

    /// <summary>Stores the user's answer (from the chat question or the Settings switch). It applies to the next download at once.</summary>
    public void Set(AutoDownloadSetting value)
    {
        var current = settings();
        if (current.AutoDownloads == value) return;
        current.AutoDownloads = value;
        save(current);
    }

    /// <summary>
    /// True when the download may proceed. Not decided: asks once through <paramref name="ask"/> (true = Allow, false = Continue without,
    /// null = no answer) and stores a definite answer. Only one question is shown at a time; a second caller waits for the first answer.
    /// </summary>
    public async Task<bool> EnsureAllowedAsync(DownloadItem item, Func<DownloadItem, CancellationToken, Task<bool?>>? ask, CancellationToken cancellationToken)
    {
        switch (State)
        {
            case AutoDownloadSetting.Allowed: return true;
            case AutoDownloadSetting.NotAllowed: return false;
        }
        if (ask is null) return false;
        await _asking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another caller may have asked while this one waited.
            if (State != AutoDownloadSetting.NotDecided) return State == AutoDownloadSetting.Allowed;
            var answer = await ask(item, cancellationToken).ConfigureAwait(false);
            if (answer is { } decided) Set(decided ? AutoDownloadSetting.Allowed : AutoDownloadSetting.NotAllowed);
            return answer == true;
        }
        finally { _asking.Release(); }
    }

    /// <summary>The question text with what is about to be downloaded (name, source, size when known).</summary>
    public static string Describe(DownloadItem item)
    {
        var parts = new List<string> { item.Name };
        if (item.Source.Length > 0) parts.Add("from " + item.Source);
        if (item.Bytes is > 0 and var bytes) parts.Add($"about {bytes / (1024.0 * 1024.0):0.#} MB");
        if (item.Destination.Length > 0) parts.Add("into " + item.Destination);
        return Question + "\nFirst download: " + string.Join(", ", parts) + ".";
    }
}
