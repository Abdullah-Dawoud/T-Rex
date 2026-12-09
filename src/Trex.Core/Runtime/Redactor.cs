using System.Text.RegularExpressions;

namespace Trex.Core.Runtime;

/// <summary>
/// Removes secrets from text before it is logged, displayed in Diagnostics or
/// copied. Applied to every log line and every diagnostic export.
/// </summary>
public static partial class Redactor
{
    /// <summary>Secrets recognised by their own shape. Matching stays inside the token's characters, so it never swallows shell syntax.</summary>
    [GeneratedRegex(@"(?ix)
        (sk-(?:proj-|ant-|or-)?[A-Za-z0-9_\-]{16,})         # OpenAI / Anthropic / OpenRouter keys
      | (\b[sr]k_(?:live|test)_[A-Za-z0-9]{16,})            # Stripe secret and restricted keys
      | (gh[pousr]_[A-Za-z0-9]{20,})                        # GitHub tokens
      | (github_pat_[A-Za-z0-9_]{20,})
      | (glpat-[A-Za-z0-9_\-]{20,})                         # GitLab personal access tokens
      | (AIza[0-9A-Za-z_\-]{30,})                           # Google API keys
      | (ya29\.[0-9A-Za-z_\-]{20,})                         # Google OAuth access tokens
      | (xox[baprs]-[A-Za-z0-9\-]{10,})                      # Slack tokens
      | (xapp-[0-9]-[A-Za-z0-9\-]{10,})                     # Slack app tokens
      | ((?:AKIA|ASIA)[0-9A-Z]{16})                          # AWS access key ids (long-term and temporary)
      | (\bhf_[A-Za-z0-9]{30,})                             # Hugging Face tokens
      | (\bnpm_[A-Za-z0-9]{36})                             # npm tokens
      | (\bpypi-[A-Za-z0-9_\-]{50,})                        # PyPI tokens
      | (\bgsk_[A-Za-z0-9]{40,})                            # Groq keys
      | (\bxai-[A-Za-z0-9]{40,})                            # xAI keys
      | (\bpplx-[A-Za-z0-9]{40,})                           # Perplexity keys
      | (\br8_[A-Za-z0-9]{30,})                             # Replicate tokens
      | (\bdop_v1_[a-f0-9]{64})                             # DigitalOcean tokens
      | (\bSG\.[A-Za-z0-9_\-]{16,}\.[A-Za-z0-9_\-]{16,})    # SendGrid keys
      | (\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,})   # JSON Web Tokens
      | (-----BEGIN[ A-Z]*PRIVATE\ KEY-----[\s\S]*?-----END[ A-Z]*PRIVATE\ KEY-----)
      | ((?<=\bBearer\s)[A-Za-z0-9._~+/=\-]{12,})
    ")]
    private static partial Regex TokenPattern();

    /// <summary>A value after a word such as "password=" or "token:". Used for logs only, never for text the user is approving.</summary>
    [GeneratedRegex(@"(?ix)
        ((?<=(?:api[_-]?key|token|secret|password|passwd|authorization)[""']?\s*[:=]\s*[""']?)[^\s""',;&]{6,})
    ")]
    private static partial Regex AssignmentPattern();

    /// <summary>
    /// An environment-style name that means a secret: the name ends in _KEY, _TOKEN, _SECRET, _PASSWORD or _CREDENTIALS. The exact-word rule above
    /// needs the word right before the "=", so every prefixed name went through in full: an .env line such as AWS_SECRET_ACCESS_KEY=... or
    /// OPENAI_API_KEY=... reached logs, session exports and shared diagnostics as written.
    /// </summary>
    [GeneratedRegex(@"(?ix)
        (?<name>\b[A-Za-z0-9_.-]*_(?:KEY|TOKEN|SECRET|PASSWORD|PASSWD|PASS|CREDENTIALS))
        (?<separator>\s*[:=]\s*)
        (?<quote>[""']?)
        (?<secret>[^\s""',;&]{6,})
    ")]
    private static partial Regex EnvSecretPattern();

    /// <summary>The name and separator stay readable, so the line still says which setting was there; only the value is masked.</summary>
    private static string MaskEnvSecret(Match match) =>
        $"{match.Groups["name"].Value}{match.Groups["separator"].Value}{match.Groups["quote"].Value}[REDACTED]";

    /// <summary>
    /// Credentials carried inside a URL: the password of <c>scheme://user:password@host</c>, and a query value named like a secret
    /// (<c>?token=</c>, <c>&amp;sig=</c>, <c>&amp;key=</c>). Without this rule a pasted endpoint, webhook or connection URL carries a live
    /// secret into logs, exports and shared diagnostics.
    /// </summary>
    [GeneratedRegex(@"(?ix)
        (?<scheme>[a-z][a-z0-9+.\-]*://)(?<user>[^/\s@:]+):(?<password>[^/\s@]+)@                          # scheme://user:password@host
      | (?<separator>[?\&])(?<name>api[_-]?key|access[_-]?token|token|secret|sig|signature|password|passwd|auth|key)=[^\s\&""'<>]+  # ?token=...
    ")]
    private static partial Regex UrlSecretPattern();

    /// <summary>The username stays readable; only the password is masked. A query keeps its separator and name so the URL still reads.</summary>
    private static string MaskUrlSecret(Match match) =>
        match.Groups["scheme"].Success
            ? $"{match.Groups["scheme"].Value}{match.Groups["user"].Value}:[REDACTED]@"
            : $"{match.Groups["separator"].Value}{match.Groups["name"].Value}=[REDACTED]";

    /// <summary>
    /// Terminal colour, cursor and title sequences. Provider output carries them, they are instructions to a terminal rather than
    /// text, and a log that keeps them shows "[0m" glued to the next word and a box where the escape byte was.
    /// </summary>
    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)|\x1B[ -/]*[@-Z\\^_a-z{|}~]")]
    private static partial Regex AnsiPattern();

    /// <summary>The same text with terminal sequences removed. Used wherever provider output becomes something a person reads.</summary>
    public static string StripAnsi(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        var stripped = AnsiPattern().Replace(text, "");
        // Provider output does not always arrive a line at a time: a text delta or a streamed chunk can end inside a
        // sequence, with "ESC [ 3" here and "2m" starting the next one. Every complete sequence is already gone, so an
        // escape byte still left is an unfinished one, and its parameters would otherwise reach the reader as words. The
        // unfinished tail is dropped; a sequence split across two chunks loses its escape bytes and never its text.
        var unfinished = stripped.LastIndexOf('\x1B');
        return unfinished >= 0 ? stripped[..unfinished] : stripped;
    }

    /// <summary>
    /// Text with terminal control sequences removed, for anything stored or shown. A provider writes colour codes into its output, and they
    /// were being saved into a chat's reason and drawn on screen as "[93m[1m[0m".
    /// </summary>
    public static string StripControl(string text) => string.IsNullOrEmpty(text) ? text : StripAnsi(text);

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        text = StripAnsi(text);
        // URLs first: their credentials are inside characters the token rules would only partly match.
        var withoutUrls = UrlSecretPattern().Replace(text, MaskUrlSecret);
        var withoutTokens = TokenPattern().Replace(withoutUrls, "[REDACTED]");
        return AssignmentPattern().Replace(EnvSecretPattern().Replace(withoutTokens, MaskEnvSecret), "[REDACTED]");
    }

    /// <summary>
    /// Text the user is asked to approve (a command, a tool call's arguments). Nothing is removed and nothing is cut: every character
    /// stays visible except a recognised secret token, which is replaced by a marker that shows its first characters and its length,
    /// so the user sees that something is there and how long it is. The "key=value" rule is not applied, because it can hide shell
    /// syntax that follows a word like "token=".
    /// </summary>
    public static string MaskForApproval(string? text, out int masked)
    {
        var count = 0;
        var result = string.IsNullOrEmpty(text) ? text ?? string.Empty : TokenPattern().Replace(text, match =>
        {
            count++;
            var start = match.Value.StartsWith("-----BEGIN", StringComparison.Ordinal) ? "-----BEGIN" : match.Value[..Math.Min(4, match.Value.Length)];
            return $"[secret {start}…, {match.Value.Length} characters]";
        });
        masked = count;
        return ShowInvisible(result);
    }

    /// <summary>
    /// Makes characters that change how text looks without being seen (bidirectional overrides, zero-width and other format or control
    /// characters) visible as \u{XXXX}, so approved text reads exactly as it runs. Line breaks and tabs stay.
    /// </summary>
    public static string ShowInvisible(string text)
    {
        if (!text.Any(IsInvisible)) return text;
        var builder = new System.Text.StringBuilder(text.Length + 16);
        foreach (var character in text)
            if (IsInvisible(character)) builder.Append("\\u{").Append(((int)character).ToString("X4")).Append('}');
            else builder.Append(character);
        return builder.ToString();
    }

    private static bool IsInvisible(char character) => character is not ('\n' or '\t' or '\r')
        && char.GetUnicodeCategory(character) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Control;

    /// <summary>Replaces the user's home folder with "~" so shared diagnostics do not reveal the account name.</summary>
    public static string RedactPaths(string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home) || string.IsNullOrEmpty(text)) return text;
        return text.Replace(home, "~", OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static readonly System.Text.RegularExpressions.Regex OwnedWorkspace =
        new(@"(?:~|[A-Za-z]:|/)[^\s""'`<>|]*?[\\/]workspaces[\\/][0-9a-fA-F]{32}(?![0-9a-fA-F])", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// The text as a person reads it on a screen: the home folder is "~", and the folder T-Rex makes for a chat without a project, whose name is a
    /// 32-character id, is "the temporary workspace folder". The id names nothing a person knows and was the loudest thing on the line. Diagnostics
    /// that are shared keep the id (ForSharing); every surface a person reads goes through this.
    /// </summary>
    public static string ForReading(string text) => OwnedWorkspace.Replace(RedactPaths(text), "the temporary workspace folder");

    public static string ForSharing(string? text) => RedactPaths(Redact(text));
}
