using System.Text.RegularExpressions;
using Trex.Core.Runtime;

namespace Trex.Core.Agents;

public enum SignInOutcome { SignedIn, NeedsTerminal, Failed, TimedOut, Cancelled }

public sealed record SignInResult(SignInOutcome Outcome, string Detail, Uri? Page = null);

/// <summary>
/// Signs an agent in without a terminal: T-Rex runs the agent's own browser sign-in command in the background, opens the sign-in page
/// it prints (only when the agent did not open a browser itself), and finishes as soon as the agent reports that the account is ready.
/// Only agents whose sign-in needs no typing have a background command; the others keep the interactive terminal.
/// </summary>
public static partial class OneClickSignIn
{
    /// <summary>The non-interactive browser sign-in command of an agent, or null when its sign-in needs a terminal.</summary>
    public static IReadOnlyList<string>? BackgroundArguments(string agentId) => agentId switch
    {
        "claude-code" => ["auth", "login"],
        "codex" => ["login"],
        _ => null,
    };

    [GeneratedRegex(@"https://[^\s""'<>)\]]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex PageUrl();

    /// <summary>The agent waits for typed input (a pasted code or a menu choice): this sign-in cannot finish in the background.</summary>
    [GeneratedRegex(@"paste|enter (the |your )?(code|token)|authorization code|select (a|an|the) |choose (a|an|the) |\(y/n\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex AsksForInput();

    /// <summary>Hosts that may receive a sign-in: the sign-in sites of the supported agents. A subdomain of a listed host also counts.</summary>
    public static readonly IReadOnlyList<string> LoginDomains =
        ["claude.ai", "claude.com", "anthropic.com", "auth.openai.com", "openai.com", "chatgpt.com", "github.com", "accounts.google.com", "google.com"];

    public static bool IsLoginHost(string host) =>
        LoginDomains.Any(domain => host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));

    /// <summary>The agent says it opened the browser. A negative line such as "could not open a browser" does not match.</summary>
    [GeneratedRegex(@"\b(opened|opening)\b[^.\r\n]{0,40}\bbrowser\b|\bbrowser\b[^.\r\n]{0,15}\b(has |was )?(been )?opened\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex BrowserOpened();

    [GeneratedRegex(@"\b(not|never|unable|failed|cannot|could ?n.t)\b|n't\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Negative();

    public static bool SaysBrowserOpened(string line)
    {
        try { return BrowserOpened().IsMatch(line) && !Negative().IsMatch(line); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    /// <summary>The first https link of a known sign-in site in a line of sign-in output, without trailing punctuation. Other links are ignored.</summary>
    public static Uri? FindPage(string line)
    {
        try
        {
            foreach (Match match in PageUrl().Matches(line))
            {
                var text = match.Value.TrimEnd('.', ',', ';', ':');
                if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && IsLoginHost(uri.Host)) return uri;
            }
            return null;
        }
        catch (RegexMatchTimeoutException) { return null; }
    }

    public static bool NeedsTyping(string line)
    {
        try { return AsksForInput().IsMatch(line); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    /// <param name="openPage">Opens a sign-in page in the user's browser.</param>
    /// <param name="signedIn">Asks the agent whether its account is ready (its own status check).</param>
    public static async Task<SignInResult> RunAsync(ProcessRunner runner, string executable, IReadOnlyList<string> arguments, string workingDirectory,
        Action<Uri> openPage, Func<CancellationToken, Task<bool>> signedIn, TimeSpan timeout, CancellationToken cancellationToken,
        IDictionary<string, string?>? environment = null)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var gate = new object();
        Uri? page = null;
        var agentOpenedBrowser = false;
        var pageOpened = false;
        var pageFound = DateTimeOffset.MaxValue;
        var needsTerminal = false;
        // The sign-in page is opened here when the agent did not say it opened a browser itself within this time.
        var browserGrace = TimeSpan.FromSeconds(4);
        void OpenPageOnce()
        {
            lock (gate)
            {
                if (pageOpened || page is null) return;
                pageOpened = true;
                openPage(page);
            }
        }
        void Read(string line)
        {
            lock (gate)
            {
                if (SaysBrowserOpened(line)) agentOpenedBrowser = true;
                if (page is null && FindPage(line) is { } found) { page = found; pageFound = DateTimeOffset.UtcNow; }
                if (NeedsTyping(line)) { needsTerminal = true; stop.Cancel(); }
            }
        }
        var process = runner.RunAsync(new ProcessRequest
        {
            FileName = executable, Arguments = arguments, WorkingDirectory = workingDirectory,
            Timeout = timeout, Label = "One-click sign-in", OnStdoutLine = Read, OnStderrLine = Read,
            // The agent's own environment (CliAgentAdapter.AgentEnvironment), the same one its sign-in check and runs use, so the sign-in
            // is saved where they read it. Without one, the allowlist drops CLAUDE_CONFIG_DIR, XDG_*, proxy settings and the managed PATH.
            Environment = environment,
        }, stop.Token);
        // Some sign-in commands keep running after the account is ready; the agent's own status check ends the wait early.
        while (!process.IsCompleted && !stop.IsCancellationRequested)
        {
            try { await Task.WhenAny(process, Task.Delay(TimeSpan.FromSeconds(3), stop.Token)).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            if (process.IsCompleted || stop.IsCancellationRequested) break;
            bool waitedLongEnough;
            lock (gate) waitedLongEnough = !agentOpenedBrowser && DateTimeOffset.UtcNow - pageFound >= browserGrace;
            if (waitedLongEnough) OpenPageOnce();
            bool ready;
            try { ready = await signedIn(stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { ready = false; }
            if (ready) { stop.Cancel(); await Observe(process).ConfigureAwait(false); return new(SignInOutcome.SignedIn, "Signed in.", page); }
        }
        var result = await Observe(process).ConfigureAwait(false);
        lock (gate) { if (!agentOpenedBrowser) OpenPageOnce(); }
        if (needsTerminal) return new(SignInOutcome.NeedsTerminal, "The sign-in asks for typed input.", page);
        if (cancellationToken.IsCancellationRequested) return new(SignInOutcome.Cancelled, "Sign-in cancelled.", page);
        bool done;
        try { done = await signedIn(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { done = false; }
        if (done) return new(SignInOutcome.SignedIn, "Signed in.", page);
        if (result?.Outcome == ProcessOutcome.TimedOut) return new(SignInOutcome.TimedOut, "The sign-in did not finish in time.", page);
        var detail = (result is null ? "" : result.Stderr.Length > 0 ? result.Stderr : result.Stdout).Trim();
        return new(SignInOutcome.Failed, Redactor.Redact(detail.Length > 300 ? detail[..300] : detail), page);
    }

    private static async Task<ProcessResult?> Observe(Task<ProcessResult> process)
    {
        try { return await process.ConfigureAwait(false); }
        catch (OperationCanceledException) { return null; }
    }
}
