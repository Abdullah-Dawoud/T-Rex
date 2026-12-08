using System.Diagnostics;
using System.Text;
using Trex.Core.Platform;

namespace Trex.Core.Runtime;

/// <summary>
/// A user-owned, persistent shell with UTF-8 pipes. This is not a PTY: console-only
/// programs, fullscreen applications and terminal control sequences are unsupported.
/// Never use this class to execute agent tool requests or bypass their approvals.
/// The owning terminal tab must stop this session when closed.
/// </summary>
public sealed class InteractiveTerminalSession(IPlatformService platform, string workingDirectory, TrexLog? log = null) : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _input = new(1, 1);
    private Process? _process;
    /// <summary>The shell's process group when the shell was started as its group leader, otherwise 0.</summary>
    private int _processGroup;
    private bool _windowsShell;
    private bool _disposed;
    private int _commandsPending;
    private readonly string _reportPrefix = "\u001eTREX_" + Guid.NewGuid().ToString("N") + ":";
    private string _reportPending = "";
    private Task _completion = Task.CompletedTask;
    public string InitialDirectory { get; } = Path.GetFullPath(workingDirectory);
    public string CurrentDirectory { get; private set; } = Path.GetFullPath(workingDirectory);
    public string ShellName { get; private set; } = "Shell";
    public bool IsCommandRunning => Volatile.Read(ref _commandsPending) > 0;
    public event Action? PromptChanged;
    public Task Completion { get { lock (_gate) return _completion; } }
    public bool IsRunning { get { lock (_gate) return _process is { HasExited: false }; } }
    /// <summary>Chunk callback; true means stderr. No input or output is persisted or logged.</summary>
    public event Action<bool, string>? Output;

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_process is not null || !_completion.IsCompleted)
                throw new InvalidOperationException("Stop the current shell before restarting.");
            if (!Directory.Exists(InitialDirectory)) throw new DirectoryNotFoundException("Project folder no longer exists.");
            var windows = platform.Os == OsKind.Windows;
            _windowsShell = windows;
            var shell = windows ? platform.FindExecutable("pwsh") ?? platform.FindExecutable("powershell")
                : platform.FindExecutable("sh");
            if (shell is null || !File.Exists(shell)) throw new FileNotFoundException("No supported shell found.");
            ShellName = Path.GetFileNameWithoutExtension(shell);
            CurrentDirectory = InitialDirectory;
            _reportPending = "";
            _processGroup = 0;
            Interlocked.Exchange(ref _commandsPending, 0);
            // A stopped shell used to leave its children running: they are reparented the moment the shell dies, and a tree walk
            // that runs afterwards can no longer see them. Starting the shell as its own group leader keeps the whole tree
            // addressable for its whole life, so stopping it stops what the person started (a build, a server).
            var setsid = windows ? null : SessionLeader();
            var info = new ProcessStartInfo(setsid ?? shell)
            {
                WorkingDirectory = InitialDirectory,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
            };
            // Reading commands from stdin preserves shell variables, directory and native-program input.
            if (setsid is not null) info.ArgumentList.Add(shell);
            foreach (var argument in windows ? new[] { "-NoLogo", "-NoProfile", "-Command", "-" } : new[] { "-s" })
                info.ArgumentList.Add(argument);
            info.Environment.Clear();
            foreach (var pair in platform.ChildEnvironment())
                if (pair.Value is not null) info.Environment[pair.Key] = pair.Value;
            var process = new Process { StartInfo = info };
            try
            {
                if (!process.Start()) throw new InvalidOperationException("Shell did not start.");
                if (windows)
                {
                    process.StandardInput.WriteLine("$OutputEncoding = [Console]::InputEncoding = [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)");
                    process.StandardInput.Flush();
                }
                _process = process;
                // setsid makes this pid the leader of a new group, so the group id is the pid. Killing a group that never existed
                // is harmless, which is why this does not need to be verified before it is used.
                if (setsid is not null) _processGroup = process.Id;
                log?.Write("user_terminal_started", new { origin = "user", pid = process.Id, shell = Path.GetFileName(shell), transport = "pipes", group = _processGroup });
                _completion = MonitorAsync(process);
            }
            catch { ProcessRunner.KillTree(process); process.Dispose(); throw; }
        }
    }

    /// <summary>The setsid program, which makes the shell it launches the leader of a new process group. Absent on some systems.</summary>
    private static string? SessionLeader() =>
        new[] { "/usr/bin/setsid", "/bin/setsid" }.FirstOrDefault(File.Exists);

    public Task SendLineAsync(string text) => WriteInputAsync(text, "program_input");

    private async Task WriteInputAsync(string text, string kind)
    {
        await _input.WaitAsync().ConfigureAwait(false);
        try
        {
            Process process;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                process = _process is { HasExited: false } running ? running
                    : throw new InvalidOperationException("Shell stopped. Choose Restart shell to start a new session.");
            }
            await process.StandardInput.WriteLineAsync(text).ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
            log?.Write("user_terminal_input", new { origin = "user", pid = process.Id, kind });
        }
        finally { _input.Release(); }
    }

    /// <summary>
    /// Sends shell code using an ASCII envelope on Windows. Windows PowerShell caches
    /// its original stdin code page before bootstrap, so raw UTF-8 commands corrupt Unicode.
    /// Use SendLineAsync instead when the active program is waiting for input.
    /// </summary>
    public async Task SendCommandAsync(string command)
    {
        // The shell reports its actual location after completion. Report frames are
        // transport metadata, removed before output reaches the UI or audit log.
        var report = DirectoryReport();
        var text = _windowsShell
            ? "try { . ([scriptblock]::Create([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes(command)) + "')))) } finally { " + report + " }"
            // One input line: a program that reads stdin must not consume the directory report as its answer.
            : "eval \"$(printf '%s' '" + Convert.ToBase64String(Encoding.UTF8.GetBytes(command)) + "' | base64 -d)\"; " + report;
        Interlocked.Increment(ref _commandsPending);
        try { await WriteInputAsync(text, "shell_command").ConfigureAwait(false); }
        catch { Interlocked.Decrement(ref _commandsPending); throw; }
    }

    private string DirectoryReport() => _windowsShell
        ? "[Console]::Write([char]30 + '" + _reportPrefix[1..] + "' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string](Get-Location).Path)) + [char]31)"
        : "printf '\\036" + _reportPrefix[1..] + "%s\\037' \"$PWD\"";

    public async Task StopAsync()
    {
        Task completion;
        lock (_gate)
        {
            if (_process is { } process)
            {
                log?.Write("user_terminal_stopping", new { origin = "user", pid = process.Id, group = _processGroup });
                // The group first: it reaches the children the shell started. The tree walk afterwards covers a shell that was not
                // started as a group leader.
                if (_processGroup != 0) ProcessRunner.KillProcessGroup(_processGroup);
                ProcessRunner.KillTree(process);
            }
            completion = _completion;
        }
        await completion.ConfigureAwait(false);
    }

    private async Task MonitorAsync(Process process)
    {
        using var cancelPumps = new CancellationTokenSource();
        var pumps = Task.WhenAll(PumpAsync(process.StandardOutput, false, cancelPumps.Token),
            PumpAsync(process.StandardError, true, cancelPumps.Token));
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            log?.Write("user_terminal_exited", new { origin = "user", pid = process.Id, exit = process.ExitCode });
            // A descendant may retain a pipe after the shell exits. Never wait forever for EOF.
            try { await pumps.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (TimeoutException) { cancelPumps.Cancel(); }
        }
        finally
        {
            cancelPumps.Cancel();
            await DrainPumpsAsync(pumps, () =>
            {
                try { process.StandardOutput.BaseStream.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
                try { process.StandardError.BaseStream.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            }, PumpGrace).ConfigureAwait(false);
            lock (_gate) { if (ReferenceEquals(_process, process)) _process = null; }
            Interlocked.Exchange(ref _commandsPending, 0);
            SignalPromptChanged();
            process.Dispose();
        }
    }

    /// <summary>How long a cancelled pump may take to stop before its pipe is closed under it, and again after that.</summary>
    internal static readonly TimeSpan PumpGrace = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Waits for cancelled output pumps without hanging. Cancelling a read over an anonymous pipe does not interrupt a read already
    /// blocked in the operating system, so a descendant that keeps the pipe open would hold the session forever. After the grace
    /// period the pipes are closed, which ends a blocked read; if the pumps still have not stopped, they are left to finish on their
    /// own (their faults observed) and the session completes.
    /// </summary>
    internal static async Task DrainPumpsAsync(Task pumps, Action closePipes, TimeSpan grace)
    {
        if (await StoppedAsync(pumps, grace).ConfigureAwait(false)) return;
        closePipes();
        if (await StoppedAsync(pumps, grace).ConfigureAwait(false)) return;
        _ = pumps.ContinueWith(task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    private static async Task<bool> StoppedAsync(Task task, TimeSpan wait)
    {
        try { await task.WaitAsync(wait).ConfigureAwait(false); return true; }
        catch (TimeoutException) { return false; }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { return true; }
    }

    private async Task PumpAsync(StreamReader reader, bool error, CancellationToken cancellationToken)
    {
        var buffer = new char[2048];
        try
        {
            while (await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) is var count && count > 0)
            {
                try
                {
                    var text = new string(buffer, 0, count);
                    if (error) Output?.Invoke(true, text);
                    else ReceiveOutput(text);
                }
                catch (Exception) { /* A closed UI callback must not block the shell pipes. */ }
            }
        }
        catch (IOException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private void ReceiveOutput(string text)
    {
        _reportPending += text;
        while (_reportPending.Length > 0)
        {
            var start = _reportPending.IndexOf(_reportPrefix, StringComparison.Ordinal);
            if (start < 0)
            {
                var held = 0;
                for (var size = 1; size < _reportPrefix.Length && size <= _reportPending.Length; size++)
                    if (_reportPending.EndsWith(_reportPrefix[..size], StringComparison.Ordinal)) held = size;
                var visible = _reportPending.Length - held;
                if (visible > 0) Output?.Invoke(false, _reportPending[..visible]);
                _reportPending = _reportPending[visible..];
                return;
            }
            if (start > 0) { Output?.Invoke(false, _reportPending[..start]); _reportPending = _reportPending[start..]; }
            var end = _reportPending.IndexOf('\u001f', _reportPrefix.Length);
            if (end < 0)
            {
                if (_reportPending.Length > 32768) _reportPending = "";
                return;
            }
            var location = _reportPending[_reportPrefix.Length..end];
            _reportPending = _reportPending[(end + 1)..];
            try
            {
                CurrentDirectory = _windowsShell ? Encoding.UTF8.GetString(Convert.FromBase64String(location)) : location;
                if (Volatile.Read(ref _commandsPending) > 0) Interlocked.Decrement(ref _commandsPending);
                SignalPromptChanged();
            }
            catch (FormatException) { /* Ignore malformed shell transport metadata. */ }
        }
    }

    private void SignalPromptChanged()
    {
        try { PromptChanged?.Invoke(); } catch (Exception) { }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate) _disposed = true;
        await StopAsync().ConfigureAwait(false);
    }
}
