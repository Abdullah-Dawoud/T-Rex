using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Trex.Core.Platform;

/// <summary>Behaviour shared by macOS and Linux.</summary>
[UnsupportedOSPlatform("windows")]
public abstract class UnixPlatformServiceBase(AppPaths paths) : PlatformServiceBase(paths)
{
    protected static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>File.Delete throws when the folder is missing too, which on a fresh account is the usual case.</summary>
    protected static void DeleteIfThere(string path) { if (File.Exists(path)) File.Delete(path); }

    protected override IReadOnlyList<string> BuildSearchPath()
    {
        var list = new List<string>();
        AddPathEntries(list, Environment.GetEnvironmentVariable("PATH"));
        // Apps started from the Dock, Finder or a desktop launcher get a minimal
        // PATH. Ask the user's login shell for the PATH a terminal would have.
        AddPathEntries(list, ReadLoginShellPath());
        foreach (var extra in ExtraSearchDirectories()) AddPathEntry(list, extra);
        return list;
    }

    private static string? ReadLoginShellPath()
    {
        if (Environment.GetEnvironmentVariable("TREX_SKIP_LOGIN_SHELL") == "1") return null;
        var shell = Environment.GetEnvironmentVariable("SHELL");
        if (string.IsNullOrWhiteSpace(shell) || !File.Exists(shell)) shell = OperatingSystem.IsMacOS() ? "/bin/zsh" : "/bin/sh";
        const string marker = "__TREX_PATH__";
        var output = RunHelper(shell, ["-ilc", $"printf '{marker}%s{marker}' \"$PATH\""], timeoutMs: 4000);
        if (output is null) return null;
        var start = output.IndexOf(marker, StringComparison.Ordinal);
        var end = start < 0 ? -1 : output.IndexOf(marker, start + marker.Length, StringComparison.Ordinal);
        return start >= 0 && end > start ? output[(start + marker.Length)..end] : null;
    }

    protected override IEnumerable<string> ExtraSearchDirectories()
    {
        yield return "/opt/homebrew/bin";
        yield return "/usr/local/bin";
        yield return "~/.local/bin";
        yield return "~/bin";
        yield return "~/.npm-global/bin";
        yield return "~/.bun/bin";
        yield return "~/.volta/bin";
        yield return "~/.cargo/bin";
        var nvm = Path.Combine(Home, ".nvm", "versions", "node");
        if (Directory.Exists(nvm))
        {
            foreach (var version in Directory.GetDirectories(nvm).OrderByDescending(item => item, StringComparer.Ordinal))
                yield return Path.Combine(version, "bin");
        }
    }

    protected override IEnumerable<string> CandidateFileNames(string name) { yield return name; }

    public override bool IsExecutable(string path)
    {
        if (!File.Exists(path)) return false;
        var mode = File.GetUnixFileMode(path);
        return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
    }

    public override bool Notify(string title, string body) => NotifyCore(title, body);
    protected abstract bool NotifyCore(string title, string body);
}

[SupportedOSPlatform("macos")]
public sealed class MacPlatformService(AppPaths paths) : UnixPlatformServiceBase(paths)
{
    public override OsKind Os => OsKind.MacOS;
    public override string ShortcutModifier => "Cmd";
    public override string FileManagerName => "Finder";

    public override IEnumerable<string> KnownToolLocations(string toolId) => toolId switch
    {
        "ollama" => ["/Applications/Ollama.app/Contents/Resources/ollama", "/usr/local/bin/ollama", "/opt/homebrew/bin/ollama"],
        "claude-code" => ["~/.claude/local/claude", "~/.local/bin/claude"],
        "antigravity" => ["~/.local/bin/agy", "~/.agy/bin/agy", "/usr/local/bin/agy", "/opt/homebrew/bin/agy"],
        "vscode" => ["/Applications/Visual Studio Code.app", "~/Applications/Visual Studio Code.app"],
        "cursor" => ["/Applications/Cursor.app", "~/Applications/Cursor.app"],
        "windsurf" => ["/Applications/Windsurf.app"],
        "antigravity-ide" => ["/Applications/Antigravity.app"],
        "zed" => ["/Applications/Zed.app"],
        "jetbrains" => ["/Applications/IntelliJ IDEA.app", "/Applications/PyCharm.app", "/Applications/Rider.app", "/Applications/WebStorm.app"],
        _ => [],
    };

    public override void OpenPath(string path) => StartDetached("/usr/bin/open", path);
    protected override void OpenUrlCore(string url) => StartDetached("/usr/bin/open", url);
    public override void RevealInFileManager(string path) => StartDetached("/usr/bin/open", "-R", path);
    public override bool OpenTerminal(string directory) => StartDetached("/usr/bin/open", "-a", "Terminal", directory);

    public override bool RunInTerminal(string fileName, IReadOnlyList<string> arguments, string directory)
    {
        // Terminal.app only accepts a command line; every part is shell-quoted,
        // then escaped for the AppleScript string literal.
        var command = "cd " + ShellQuote(directory) + " && " + string.Join(' ', new[] { fileName }.Concat(arguments).Select(ShellQuote));
        var literal = command.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return StartDetached("/usr/bin/osascript", "-e", "tell application \"Terminal\" to activate", "-e", $"tell application \"Terminal\" to do script \"{literal}\"");
    }

    // Title and body are passed as script arguments, never spliced into AppleScript source.
    protected override bool NotifyCore(string title, string body) => StartDetached("/usr/bin/osascript",
        "-e", "on run argv", "-e", "display notification (item 2 of argv) with title (item 1 of argv)", "-e", "end run", title, body);

    private static string LaunchAgentFile(string label) => Path.Combine(Home, "Library", "LaunchAgents", label + ".plist");
    private static string LaunchAgentPath => LaunchAgentFile(TrexInfo.MacBundleId);
    public override bool IsStartWithSystemEnabled() => File.Exists(LaunchAgentPath) || File.Exists(LaunchAgentFile(EarlierNames.MacStartLabel));

    public override void SetStartWithSystem(bool enabled, string executablePath)
    {
        // Either choice replaces the entry an earlier version wrote.
        DeleteIfThere(LaunchAgentFile(EarlierNames.MacStartLabel));
        if (!enabled) { DeleteIfThere(LaunchAgentPath); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(LaunchAgentPath)!);
        var escaped = System.Security.SecurityElement.Escape(executablePath);
        File.WriteAllText(LaunchAgentPath, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key><string>{TrexInfo.MacBundleId}</string>
              <key>ProgramArguments</key><array><string>{escaped}</string><string>--minimized</string></array>
              <key>RunAtLoad</key><true/>
            </dict>
            </plist>
            """);
    }

    /// <summary>The keychain service name a profile that keeps its data in the usual place uses: every one of its secrets lives under it.</summary>
    internal const string KeychainService = "Trex";

    /// <summary>
    /// The service name this profile's secrets live under. The keychain belongs to the login rather than to the profile folder, so a profile
    /// that keeps its data somewhere else (a portable install, or a test sandbox with its own <c>TREX_HOME</c>) would otherwise read, and
    /// overwrite, the default profile's secrets: the isolation the profile folder gives would stop at the keychain, and one profile's sign-in
    /// would answer for another's. Such a profile gets a service name of its own, worked out from its folder. The default profile keeps the
    /// plain name every release has used, so the secrets users already stored still read.
    /// </summary>
    internal string KeychainServiceName => KeychainServiceFor(Paths.DataRoot);

    /// <summary>The service name for the profile rooted at <paramref name="dataRoot"/>: the same folder always gives the same name.</summary>
    internal static string KeychainServiceFor(string dataRoot)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
        if (string.Equals(root, PlatformFactory.DefaultMacDataRoot, StringComparison.OrdinalIgnoreCase)) return KeychainService;
        return KeychainService + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root)))[..16].ToLowerInvariant();
    }

    /// <summary>
    /// The arguments that store one secret without the value on the command line: security prompts for the password and for its confirmation, and
    /// both answers travel on stdin. A quote, backslash or newline in a value is then just a line of input, never a command.
    /// </summary>
    internal static IReadOnlyList<string> KeychainStdinArguments(string service, string key) =>
        ["add-generic-password", "-U", "-s", service, "-a", key, "-w"];

    /// <summary>The same arguments, under the default profile's service name.</summary>
    internal static IReadOnlyList<string> KeychainStdinArguments(string key) => KeychainStdinArguments(KeychainService, key);

    /// <summary>The two answers the prompt asks for: the secret, then the same secret again, each on its own line.</summary>
    internal static string KeychainStdin(string value) => value + "\n" + value + "\n";

    /// <summary>
    /// How one secret is written: the arguments, and the stdin that answers security's two prompts. Null when the value cannot be typed at a
    /// prompt (it contains a line break). Such a value is refused rather than passed as an argument, because an argument is readable from the
    /// process list by any other account while security runs, which is the exposure this path exists to avoid.
    /// </summary>
    internal static (IReadOnlyList<string> Arguments, string Stdin)? KeychainWrite(string service, string key, string value) =>
        value.Contains('\n') || value.Contains('\r') ? null : (KeychainStdinArguments(service, key), KeychainStdin(value));

    /// <summary>How one secret is written, under the default profile's service name.</summary>
    internal static (IReadOnlyList<string> Arguments, string Stdin)? KeychainWrite(string key, string value) =>
        KeychainWrite(KeychainService, key, value);

    protected override ISecureStore CreateSecureStore()
    {
        const string tool = "/usr/bin/security";
        // This profile's own service name, so a second profile in the same login cannot read these secrets or answer for them.
        var service = KeychainServiceName;
        // The secret is answered at security's own prompt, so it is never in the process arguments. A value that cannot be typed at that prompt
        // is refused with a reason instead of being written as an argument.
        bool Store(string key, string value)
        {
            if (KeychainWrite(service, key, value) is not { } write)
            {
                Trex.Core.Runtime.Background.Log?.Write("keychain_write_refused", new { key, reason = "the value contains a line break, which the keychain prompt cannot accept" });
                return false;
            }
            return RunHelper(tool, write.Arguments, write.Stdin) is not null;
        }
        return new CommandKeyringStore("macOS Keychain", Paths.Secrets,
            set: Store,
            get: key => RunHelper(tool, ["find-generic-password", "-s", service, "-a", key, "-w"])?.TrimEnd('\n'),
            delete: key => RunHelper(tool, ["delete-generic-password", "-s", service, "-a", key]) is not null);
    }
}

[SupportedOSPlatform("linux")]
public sealed class LinuxPlatformService(AppPaths paths) : UnixPlatformServiceBase(paths)
{
    /// <summary>The service name T-Rex's keys have in the desktop's keyring.</summary>
    private const string Service = "trex";

    public override OsKind Os => OsKind.Linux;
    public override string ShortcutModifier => "Ctrl";
    public override string FileManagerName => "file manager";

    protected override IEnumerable<string> ExtraSearchDirectories() => base.ExtraSearchDirectories().Append("/snap/bin");

    public override IEnumerable<string> KnownToolLocations(string toolId) => toolId switch
    {
        "vscode" => ["/usr/bin/code", "/usr/share/code/code", "/snap/bin/code"],
        "cursor" => ["/usr/bin/cursor", "/opt/Cursor/cursor"],
        "zed" => ["~/.local/bin/zed"],
        "ollama" => ["/usr/local/bin/ollama", "/usr/bin/ollama"],
        "claude-code" => ["~/.claude/local/claude", "~/.local/bin/claude"],
        "antigravity" => ["~/.local/bin/agy", "~/.agy/bin/agy", "/usr/local/bin/agy", "/usr/bin/agy"],
        _ => [],
    };

    private string? Opener => FindExecutable("xdg-open");
    public override void OpenPath(string path) { if (Opener is { } opener) StartDetached(opener, path); }
    protected override void OpenUrlCore(string url) { if (Opener is { } opener) StartDetached(opener, url); }
    public override void RevealInFileManager(string path) => OpenPath(Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path);

    public override bool OpenTerminal(string directory)
    {
        if (FindExecutable("x-terminal-emulator") is { } generic) return StartDetachedIn(generic, directory);
        if (FindExecutable("gnome-terminal") is { } gnome) return StartDetached(gnome, "--working-directory=" + directory);
        if (FindExecutable("konsole") is { } konsole) return StartDetached(konsole, "--workdir", directory);
        if (FindExecutable("xterm") is { } xterm) return StartDetachedIn(xterm, directory);
        return false;
    }

    public override bool RunInTerminal(string fileName, IReadOnlyList<string> arguments, string directory)
    {
        string[] command = [fileName, .. arguments];
        if (FindExecutable("gnome-terminal") is { } gnome) return StartDetachedIn(gnome, directory, ["--", .. command]);
        if (FindExecutable("konsole") is { } konsole) return StartDetachedIn(konsole, directory, ["-e", .. command]);
        if (FindExecutable("x-terminal-emulator") is { } generic) return StartDetachedIn(generic, directory, ["-e", .. command]);
        if (FindExecutable("xterm") is { } xterm) return StartDetachedIn(xterm, directory, ["-e", .. command]);
        return false;
    }

    private static bool StartDetachedIn(string fileName, string directory, IReadOnlyList<string>? arguments = null)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(fileName) { UseShellExecute = false, WorkingDirectory = directory };
            foreach (var argument in arguments ?? []) psi.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(psi);
            return process is not null;
        }
        catch (Exception) { return false; }
    }

    protected override bool NotifyCore(string title, string body) =>
        FindExecutable("notify-send") is { } tool && StartDetached(tool, "--app-name=Trex", title, body);

    private static string AutostartFile(string name) => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } config ? config : Path.Combine(Home, ".config"), "autostart", name + ".desktop");
    private static string AutostartPath => AutostartFile("trex");

    public override bool IsStartWithSystemEnabled() => File.Exists(AutostartPath) || File.Exists(AutostartFile(EarlierNames.Short));

    public override void SetStartWithSystem(bool enabled, string executablePath)
    {
        // Either choice replaces the entry an earlier version wrote.
        DeleteIfThere(AutostartFile(EarlierNames.Short));
        if (!enabled) { DeleteIfThere(AutostartPath); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(AutostartPath)!);
        var exec = "\"" + executablePath.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\" --minimized";
        File.WriteAllText(AutostartPath, $"[Desktop Entry]\nType=Application\nName=Trex\nExec={exec}\nX-GNOME-Autostart-enabled=true\n", new UTF8Encoding(false));
    }

    protected override ISecureStore CreateSecureStore()
    {
        var tool = FindExecutable("secret-tool");
        if (tool is null) return new PlainFileSecureStore(Paths.Secrets);
        return new CommandKeyringStore("Secret Service (secret-tool)", Paths.Secrets,
            set: (key, value) => { if (!Store(key, value)) return false; Clear(EarlierNames.Short, key); return true; },
            get: key => Lookup(Service, key) is { Length: > 0 } value ? value : Copied(key),
            delete: key => Clear(EarlierNames.Short, key) | Clear(Service, key));

        bool Store(string key, string value) => RunHelper(tool, ["store", "--label=T-Rex " + key, "service", Service, "account", key], value) is not null;
        string? Lookup(string service, string key) => RunHelper(tool, ["lookup", "service", service, "account", key])?.TrimEnd('\n');
        bool Clear(string service, string key) => RunHelper(tool, ["clear", "service", service, "account", key]) is not null;
        // A key that an earlier version saved is under that version's service name. It is copied to this one the first time it is needed and
        // stays where it was until it is changed or deleted here, so going back to the earlier version keeps working.
        string? Copied(string key)
        {
            if (Lookup(EarlierNames.Short, key) is not { Length: > 0 } saved) return null;
            Store(key, saved);
            return saved;
        }
    }
}
