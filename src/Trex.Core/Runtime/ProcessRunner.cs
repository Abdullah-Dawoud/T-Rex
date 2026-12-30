using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Trex.Core.Platform;

namespace Trex.Core.Runtime;

public enum ProcessOutcome { Ok, ExitNonZero, TimedOut, Cancelled, StartFailed, Error }

public sealed class ProcessRequest
{
    public required string FileName { get; init; }
    public IReadOnlyList<string> Arguments { get; init; } = [];
    public required string WorkingDirectory { get; init; }
    /// <summary>Written to stdin as UTF-8 without BOM, then stdin is closed.</summary>
    public string? StdinText { get; init; }
    /// <summary>When true stdin stays open after <see cref="StdinText"/>; the caller closes it through <see cref="ProcessHandle"/>.</summary>
    public bool KeepStdinOpen { get; init; }
    /// <summary>The longest the process may run. Never longer than <see cref="ProcessLimits.HardLifetime"/>: an infinite value is replaced by that ceiling.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(15);
    /// <summary>The longest the process may print nothing. Never longer than <see cref="ProcessLimits.MaximumSilence"/>.</summary>
    public TimeSpan SilenceLimit { get; init; } = ProcessLimits.MaximumSilence;
    public IDictionary<string, string?>? Environment { get; init; }
    /// <summary>Environment variable names whose values must never appear in diagnostics.</summary>
    public IReadOnlyCollection<string> SecretEnvironmentNames { get; init; } = [];
    public string Label { get; init; } = "process";
    /// <summary>
    /// Programs with a window that this one opened stay open once it has finished well: the person asked an agent to open them. Everything
    /// without a window still ends with it, and so does everything when it is stopped or fails.
    /// </summary>
    public bool KeepOpenedWindows { get; init; }
    /// <summary>Hide user-entered command text from diagnostics.</summary>
    public bool HideCommandArguments { get; init; }
    public Action<string>? OnStdoutLine { get; init; }
    public Action<string>? OnStderrLine { get; init; }
    public Action<ProcessHandle>? OnStarted { get; init; }
    public int MaxCaptureChars { get; init; } = 4 * 1024 * 1024;
}

/// <summary>A running child process owned by T-Rex.</summary>
public sealed class ProcessHandle(Process process, Func<bool>? terminateContainment = null)
{
    private string? _hostTermination;
    internal string? HostTermination => Volatile.Read(ref _hostTermination);
    internal void RecordHostTermination(string reason) => Interlocked.CompareExchange(ref _hostTermination, reason, null);
    public int Pid => process.Id;
    public void CloseStdin() { try { process.StandardInput.Close(); } catch (Exception) { } }
    /// <summary>
    /// Whether the process has exited. A handle T-Rex cannot ask about is not evidence of an exit: answering "exited" when the answer is
    /// unknown skipped the kill, and a stuck child then kept running where nobody could see or stop it. The unknown answer is false, so
    /// the caller tries the kill, which is wrapped and harmless when there is nothing left to stop.
    /// </summary>
    public bool HasExited { get { try { return process.HasExited; } catch (Exception) { return false; } } }
    /// <summary>
    /// Stops the process and its descendants. A contained process is stopped by closing its kill-on-close job, which ends
    /// the whole tree at once; Process.Kill(entireProcessTree) would instead walk every process on the machine (hundreds of
    /// access-denied probes, measured at about 560 exceptions per kill).
    /// </summary>
    public void Kill()
    {
        if (terminateContainment?.Invoke() == true)
        {
            try { if (!process.HasExited) process.Kill(); } catch (Exception) { }
            return;
        }
        ProcessRunner.KillTree(process);
    }
    internal void KillAfterProtocolTermination()
    {
        if (HasExited) return;
        RecordHostTermination("protocol_shutdown_grace");
        Kill();
    }
    public void WriteStdinLine(string text)
    {
        var bytes = new UTF8Encoding(false).GetBytes(text + "\n");
        process.StandardInput.BaseStream.Write(bytes);
        process.StandardInput.BaseStream.Flush();
    }
}

public sealed record ProcessResult
{
    public ProcessOutcome Outcome { get; init; }
    public int? ExitCode { get; init; }
    public string Stdout { get; init; } = "";
    public string Stderr { get; init; } = "";
    public int Pid { get; init; }
    /// <summary>What was run, with secrets removed. Shown in Diagnostics.</summary>
    public string CommandLine { get; init; } = "";
    public string LaunchKind { get; init; } = "direct";
    public TimeSpan Duration { get; init; }
    public string ErrorMessage { get; init; } = "";
    public bool OutputTruncated { get; init; }
    public string? HostTermination { get; init; }
    public bool StreamsIncomplete { get; init; }
    public bool Succeeded => Outcome == ProcessOutcome.Ok;
}

/// <summary>
/// Starts agent/helper processes. User-owned interactive terminals use the separate InteractiveTerminalSession lifetime. Handles UTF-8 pipes without
/// BOM, concurrent stdout/stderr reading, timeouts, cancellation, process-tree
/// cleanup, owned-process tracking and sanitized command details.
/// </summary>
public sealed class ProcessRunner
{
    private readonly IPlatformService _platform;
    private readonly TrexLog? _log;
    private readonly ConcurrentDictionary<int, (ProcessHandle Handle, OwnedProcessJob? Job)> _owned = new();

    private readonly ConsoleWindowGuard _windowGuard;

    public ProcessRunner(IPlatformService platform, TrexLog? log = null)
    {
        _platform = platform;
        _log = log;
        _windowGuard = new ConsoleWindowGuard(() => OwnedProcessIds);
    }

    public IReadOnlyCollection<int> OwnedProcessIds => _owned.Keys.ToArray();

    public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.StartNew();
        var display = request.HideCommandArguments ? Path.GetFileName(request.FileName) + " [user command]" : DescribeCommand(request.FileName, request.Arguments, SecretValues(request));
        LaunchTarget target;
        try
        {
            if (!File.Exists(request.FileName)) throw new FileNotFoundException($"Program not found: {request.FileName}");
            if (!Directory.Exists(request.WorkingDirectory)) throw new DirectoryNotFoundException($"Folder not found: {request.WorkingDirectory}");
            target = ResolveLaunchTarget(request.FileName, request.Arguments);
        }
        catch (Exception ex)
        {
            return new ProcessResult { Outcome = ProcessOutcome.StartFailed, CommandLine = display, ErrorMessage = ex.Message, Duration = started.Elapsed };
        }

        var psi = new ProcessStartInfo(target.FileName)
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        if (target.RawArguments is not null) psi.Arguments = target.RawArguments;
        else foreach (var argument in target.Arguments) psi.ArgumentList.Add(argument);
        psi.Environment.Clear();
        // A request that names no environment gets the allowlist, never the whole user environment.
        foreach (var pair in request.Environment ?? Trex.Core.Platform.ChildEnvironments.Default(_platform))
            if (pair.Value is not null) psi.Environment[pair.Key] = pair.Value;

        var process = new Process { StartInfo = psi };
        OwnedProcessJob? containment = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!process.Start()) throw new InvalidOperationException("The program did not start.");
            containment = OwnedProcessJob.Attach(process);
        }
        catch (Exception ex)
        {
            containment?.Dispose(); KillTree(process);
            process.Dispose();
            _log?.Write("process_start_failed", new { label = request.Label, command = display, error = ex.Message });
            return new ProcessResult { Outcome = ex is OperationCanceledException && cancellationToken.IsCancellationRequested ? ProcessOutcome.Cancelled : ProcessOutcome.StartFailed,
                CommandLine = display, LaunchKind = target.Kind, ErrorMessage = ex.Message, Duration = started.Elapsed };
        }

        var pid = process.Id;
        var handle = new ProcessHandle(process, () =>
        {
            if (containment is null) return false;
            containment.Dispose(); // KILL_ON_JOB_CLOSE ends the whole contained tree.
            return true;
        });
        _owned[pid] = (handle, containment);
        _windowGuard.EnsureRunning();
        _log?.Write("process_start", new { label = request.Label, pid, command = display, kind = target.Kind, cwd = Redactor.RedactPaths(request.WorkingDirectory) });
        var stdout = new CappedBuffer(request.MaxCaptureChars);
        var stderr = new CappedBuffer(request.MaxCaptureChars);
        var launchMs = started.Elapsed.TotalMilliseconds;
        long firstOutput = -1;
        long lastOutput = started.ElapsedTicks;
        // Any byte the program prints counts as activity, not only a finished line: a program streaming without a line break is working, not stuck.
        // Never move backwards: a pump callback that was already running when the baseline was reset must not shorten the window.
        void ObserveActivity()
        {
            var now = started.ElapsedTicks;
            var seen = Interlocked.Read(ref lastOutput);
            while (now > seen)
            {
                var was = Interlocked.CompareExchange(ref lastOutput, now, seen);
                if (was == seen) return;
                seen = was;
            }
        }
        void ObserveLine(string line, Action<string>? observer)
        {
            Interlocked.CompareExchange(ref firstOutput, started.ElapsedTicks, -1);
            ObserveActivity();
            observer?.Invoke(line);
        }
        var outcome = ProcessOutcome.Error;
        var streamsIncomplete = false;
        // A handler the caller supplied that threw on a line: that line was not processed, so the run is not a clean success.
        var callbackFailures = new System.Runtime.CompilerServices.StrongBox<int>(0);
        string error = "";
        try
        {
            var lifetime = ProcessLimits.Clamp(request.Timeout, ProcessLimits.HardLifetime);
            using var timeout = new CancellationTokenSource(lifetime);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
            // The output readers stop on their own token, never on the deadline itself: after a stop or a kill they still read what the
            // program printed up to its end, so a last line (a command it started) is not lost. They are stopped only after the drain waits.
            using var readers = new CancellationTokenSource();
            // A process that prints nothing for the silence limit is stuck: it is killed the same way as one that runs out of time.
            var silenceLimit = ProcessLimits.Clamp(request.SilenceLimit, ProcessLimits.MaximumSilence);
            var silent = false;
            var watchdog = Task.Run(async () =>
            {
                try
                {
                    while (!linked.IsCancellationRequested)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(silenceLimit.TotalSeconds / 4, 0.05, 5)), linked.Token).ConfigureAwait(false);
                        var quiet = TimeSpan.FromSeconds((started.ElapsedTicks - Interlocked.Read(ref lastOutput)) / (double)Stopwatch.Frequency);
                        // A large file on a slow line outlasts the ceiling. While it still arrives, the end moves with it, up to the far limit.
                        if (lifetime == ProcessLimits.HardLifetime && started.Elapsed > lifetime - TimeSpan.FromMinutes(1) && started.Elapsed < ProcessLimits.DownloadLifetime
                            && ProgramWork.DownloadedWithin(pid, TimeSpan.FromSeconds(60))) timeout.CancelAfter(TimeSpan.FromMinutes(2));
                        // An agent says nothing while its command downloads or builds: that is waiting, not a hang.
                        if (quiet < silenceLimit || ProgramWork.WorkedWithin(pid, TimeSpan.FromSeconds(30))) continue;
                        silent = true;
                        timeout.Cancel();
                        return;
                    }
                }
                catch (OperationCanceledException) { }
            });
            request.OnStarted?.Invoke(handle);
            var stdoutPump = PumpAsync(process.StandardOutput, stdout, line => ObserveLine(line, request.OnStdoutLine), readers.Token, ObserveActivity, callbackFailures);
            var stderrPump = PumpAsync(process.StandardError, stderr, line => ObserveLine(line, request.OnStderrLine), readers.Token, ObserveActivity, callbackFailures);
            var stdinTask = WriteStdinAsync(process, request.StdinText, request.KeepStdinOpen, linked.Token);
            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
                outcome = handle.HostTermination == "runner_shutdown" ? ProcessOutcome.Cancelled
                    : process.ExitCode == 0 ? ProcessOutcome.Ok : ProcessOutcome.ExitNonZero;
                // The containment job is deliberately not closed here. Closing it ends every process in it at once, and a child the program
                // started is in it: its write end of this pipe would close before the drain could read the last line that child prints, so the
                // run would report a complete stream over output it had just destroyed. The drain below decides when the pipe is done; the
                // leftover branch closes the tree when it is not, and the finally closes it on every path, so a wrapper's servers are still
                // never left behind.
                // A drain deadline cannot change an exit already observed from the child. What the program wrote is already in the pipe, so
                // the drain follows the output rather than a fixed wait: it stops once the pipe has been quiet for a moment, which a program
                // that has exited reaches at once. A child it left behind that holds the pipe and says nothing costs that moment, not a
                // fixed wait on every run, and one that is still writing is read until it stops. The ceiling only bounds a pipe that never
                // goes quiet.
                var drain = Task.WhenAll(stdoutPump, stderrPump);
                // The quiet window is also what covers a child that was started moments before the program exited and has not finished
                // starting: a fresh Windows shell needs a few hundred milliseconds before it writes its first byte, and a quarter of a second
                // ended the answer in the middle of that start-up.
                var quietWindow = TimeSpan.FromMilliseconds(500);
                // The ceiling belongs to the drain, not to the run: a program that worked for a minute and then left a child holding the pipe
                // must get the same grace as one that exited at once, or its last output is dropped for no reason at all.
                var drainCeiling = TimeSpan.FromSeconds(10);
                var exitedAt = started.Elapsed;
                // The quiet window is measured from the exit, not from the last byte a pump happened to observe: a run longer than the
                // window whose output had not reached a callback yet would otherwise read as quiet and abandon its own drain.
                Interlocked.Exchange(ref lastOutput, started.ElapsedTicks);
                while (!drain.IsCompleted && started.Elapsed - exitedAt < drainCeiling
                    && TimeSpan.FromSeconds((started.ElapsedTicks - Interlocked.Read(ref lastOutput)) / (double)Stopwatch.Frequency) < quietWindow)
                    await Task.WhenAny(drain, Task.Delay(25, linked.Token)).ConfigureAwait(false);
                if (!drain.IsCompleted)
                {
                    streamsIncomplete = true;
                    // The program exited but something it started still holds its output open (a background child, a wrapper that
                    // returned before its own children). Nothing reads that pipe again, so the remaining tree is closed here and the
                    // run records that the program did not close cleanly, instead of leaving a process behind without a trace.
                    if (request.KeepOpenedWindows && outcome == ProcessOutcome.Ok && containment is not null && containment.EndExceptWindows() > 0)
                        handle.RecordHostTermination("windows_kept");
                    else
                    {
                        handle.RecordHostTermination("leftover_kill");
                        handle.Kill();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                outcome = cancellationToken.IsCancellationRequested ? ProcessOutcome.Cancelled : ProcessOutcome.TimedOut;
                handle.RecordHostTermination(outcome == ProcessOutcome.Cancelled ? "request_cancellation" : silent ? "silence_deadline" : "process_deadline");
                if (silent && outcome == ProcessOutcome.TimedOut)
                {
                    // The real quiet span, so the message is true: detection is granular, and the limit is a floor, not an exact second.
                    var quiet = TimeSpan.FromSeconds((started.ElapsedTicks - Interlocked.Read(ref lastOutput)) / (double)Stopwatch.Frequency);
                    error = $"The program printed nothing for {quiet.TotalMinutes:0.#} minutes and was stopped.";
                }
                // Through the handle: closing the containment job ends the contained tree, and only an uncontained process falls back to
                // the whole-machine tree walk.
                handle.Kill();
                // Read what the stopped program printed up to its end before deciding what it did.
                try { await Task.WhenAll(stdoutPump, stderrPump).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException) { }
            }
            linked.Cancel();
            readers.Cancel();
            try { await Task.WhenAll(stdinTask, stdoutPump, stderrPump, watchdog).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch (Exception) { }
            // Output a reader could not read to its end is treated as possible activity, never as silence.
            streamsIncomplete |= !stdoutPump.IsCompletedSuccessfully || !stderrPump.IsCompletedSuccessfully;
            // A line the caller's own handler threw on is output T-Rex never processed, so the run is incomplete rather than clean.
            streamsIncomplete |= Volatile.Read(ref callbackFailures.Value) > 0;
        }
        catch (Exception ex)
        {
            outcome = ProcessOutcome.Error;
            error = ex.Message;
            handle.RecordHostTermination("runner_error");
            handle.Kill();
        }
        finally
        {
            if (request.KeepOpenedWindows && outcome == ProcessOutcome.Ok) containment?.EndExceptWindows();
            containment?.Dispose();
            _owned.TryRemove(pid, out _);
        }

        int? exitCode = null;
        try { if (process.HasExited) exitCode = process.ExitCode; } catch (Exception) { }
        process.Dispose();
        var result = new ProcessResult
        {
            Outcome = outcome, ExitCode = exitCode, Pid = pid, CommandLine = display, LaunchKind = target.Kind,
            Stdout = stdout.ToString(), Stderr = stderr.ToString(), OutputTruncated = stdout.Truncated || stderr.Truncated,
            Duration = started.Elapsed, ErrorMessage = error, HostTermination = handle.HostTermination, StreamsIncomplete = streamsIncomplete,
        };
        _log?.Write("process_end", new { label = request.Label, pid, outcome = outcome.ToString(), exit = exitCode,
            seconds = Math.Round(result.Duration.TotalSeconds, 1), launchMs,
            firstOutputMs = firstOutput < 0 ? (double?)null : firstOutput * 1000.0 / Stopwatch.Frequency, hostTermination = result.HostTermination, streamsIncomplete,
            callbackFailures = Volatile.Read(ref callbackFailures.Value) });
        return result;
    }

    private static async Task WriteStdinAsync(Process process, string? text, bool keepOpen, CancellationToken token)
    {
        try
        {
            if (!string.IsNullOrEmpty(text))
            {
                var bytes = new UTF8Encoding(false).GetBytes(text);
                await process.StandardInput.BaseStream.WriteAsync(bytes, token).ConfigureAwait(false);
                await process.StandardInput.BaseStream.FlushAsync(token).ConfigureAwait(false);
            }
        }
        catch (IOException) { /* child exited before reading stdin */ }
        finally
        {
            if (!keepOpen) { try { process.StandardInput.Close(); } catch (Exception) { } }
        }
    }

    private static Task PumpAsync(StreamReader reader, CappedBuffer buffer, Action<string>? onLine, CancellationToken token,
        Action? onRead = null, System.Runtime.CompilerServices.StrongBox<int>? callbackFailures = null) =>
        ReadLinesAsync(reader, MaximumLineLength, line =>
        {
            buffer.AppendLine(line);
            if (onLine is null) return;
            try { onLine(line); }
            catch (Exception)
            {
                // A UI callback must not stop the pump, but the line it threw on was not processed: the run is reported as incomplete, never clean.
                if (callbackFailures is not null) Interlocked.Increment(ref callbackFailures.Value);
            }
        }, token, onRead);

    /// <summary>The most characters of one output line that are kept; the rest of a longer line is dropped as it is read.</summary>
    internal const int MaximumLineLength = 8 * 1024 * 1024;

    /// <summary>
    /// Reads lines in bounded chunks (line ends as ReadLine: \n, \r or \r\n). A line longer than the limit is never held whole: the
    /// first part is kept, the rest is counted and dropped, and the line is handed on with an explicit truncation marker.
    /// </summary>
    internal static async Task ReadLinesAsync(TextReader reader, int limit, Action<string> onLine, CancellationToken token, Action? onRead = null)
    {
        var chunk = new char[4096];
        var line = new StringBuilder();
        long dropped = 0;
        var afterCarriageReturn = false;
        void Emit()
        {
            var text = line.ToString();
            if (dropped > 0) text += $" [line truncated by T-Rex: {dropped} more characters were not kept]";
            line.Clear();
            dropped = 0;
            onLine(text);
        }
        int read;
        while ((read = await reader.ReadAsync(chunk.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            // Bytes arrived: the program is alive even when it has not finished a line yet.
            onRead?.Invoke();
            for (var index = 0; index < read; index++)
            {
                var ch = chunk[index];
                if (afterCarriageReturn)
                {
                    afterCarriageReturn = false;
                    if (ch == '\n') continue;
                }
                if (ch is '\n' or '\r')
                {
                    afterCarriageReturn = ch == '\r';
                    Emit();
                    continue;
                }
                if (line.Length < limit) line.Append(ch);
                else dropped++;
            }
        }
        if (line.Length > 0 || dropped > 0) Emit();
    }

    /// <summary>Counts whole-tree kills in the current async flow, so a test can tell whether a stop walked the process tree.</summary>
    internal static readonly AsyncLocal<System.Runtime.CompilerServices.StrongBox<int>?> TreeWalks = new();

    /// <summary>
    /// Kills a whole process group. A terminal shell is started as its group leader so the tree it starts stays addressable after the
    /// shell itself exits; killing only the shell leaves a build or a server running with nothing pointing at it.
    /// </summary>
    public static bool KillProcessGroup(int groupId)
    {
        if (groupId <= 0 || OperatingSystem.IsWindows()) return false;
        try
        {
            using var kill = Process.Start(new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "-c", "kill -KILL -" + groupId },
            });
            if (kill is null) return false;
            kill.WaitForExit(5000);
            return kill.HasExited && kill.ExitCode == 0;
        }
        catch (Exception) { return false; }
    }

    public static void KillTree(Process process)
    {
        if (TreeWalks.Value is { } walks) Interlocked.Increment(ref walks.Value);
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception) { }
    }

    /// <summary>Stops every process this runner started and has not seen exit (used on cancel and shutdown).</summary>
    public IReadOnlyList<int> StopAll()
    {
        var stopped = new List<int>();
        foreach (var (pid, entry) in _owned.ToArray())
        {
            if (entry.Handle.HasExited) continue;
            entry.Handle.RecordHostTermination("runner_shutdown");
            entry.Job?.Dispose();
            entry.Handle.Kill();
            stopped.Add(pid);
        }
        return stopped;
    }

    /// <summary><paramref name="RawArguments"/> is used as-is instead of <paramref name="Arguments"/> (cmd.exe needs its own quoting).</summary>
    internal sealed record LaunchTarget(string FileName, IReadOnlyList<string> Arguments, string Kind, string? RawArguments = null);

    private static readonly Regex CmdShimScript = new(@"""%(?:~)?dp0%?\\(?<script>[^""]+\.(?:js|mjs|cjs))""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // npm shims for packages that ship a native program: "%dp0%\node_modules\...\tool.exe" %*
    private static readonly Regex CmdShimExe = new(@"^""%(?:~)?dp0%?\\(?<exe>node_modules\\[^""]+\.exe)""\s+%\*\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    // cmd.exe re-parses its command line; these characters can change what runs.
    private static readonly char[] CmdMetacharacters = ['&', '|', '<', '>', '^', '%', '!', '"', '\r', '\n', '(', ')'];

    /// <summary>
    /// Windows batch files are run through cmd.exe, which has its own parsing
    /// rules. npm shims are unwrapped to node + script; any other batch file is
    /// run only when every argument is free of cmd metacharacters.
    /// </summary>
    internal LaunchTarget ResolveLaunchTarget(string fileName, IReadOnlyList<string> arguments)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (!OperatingSystem.IsWindows() || (extension != ".cmd" && extension != ".bat"))
            return new LaunchTarget(fileName, arguments, "direct");

        var directory = Path.GetDirectoryName(fileName)!;
        var content = SafeRead(fileName);
        if (CmdShimExe.Match(content) is { Success: true } native)
        {
            var exe = Path.GetFullPath(Path.Combine(directory, native.Groups["exe"].Value));
            if (exe.StartsWith(directory, StringComparison.OrdinalIgnoreCase) && File.Exists(exe)) return new LaunchTarget(exe, arguments, "exe-shim");
        }
        var match = CmdShimScript.Match(content);
        if (match.Success)
        {
            var script = Path.GetFullPath(Path.Combine(directory, match.Groups["script"].Value));
            if (File.Exists(script))
            {
                var node = Path.Combine(directory, "node.exe");
                if (!File.Exists(node)) node = _platform.FindExecutable("node") ?? "";
                if (node.Length > 0 && Path.GetExtension(node).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    return new LaunchTarget(node, [script, .. arguments], "node-shim");
            }
        }
        foreach (var argument in arguments)
        {
            if (argument.IndexOfAny(CmdMetacharacters) >= 0)
                throw new InvalidOperationException($"'{Path.GetFileName(fileName)}' is a batch file and an argument contains characters that cmd.exe would interpret. T-Rex refuses to run it this way.");
        }
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        // "/s /c" makes cmd strip only the outer pair of quotes, so a path with spaces keeps its own quotes.
        var line = string.Join(' ', new[] { fileName }.Concat(arguments).Select(QuoteForCmd));
        return new LaunchTarget(cmd, ["/d", "/s", "/c", line], "batch", "/d /s /c \"" + line + "\"");
    }

    private static string QuoteForCmd(string value) => value.Length > 0 && value.IndexOfAny([' ', '\t']) < 0 ? value : "\"" + value + "\"";

    private static string SafeRead(string path)
    {
        try { return new FileInfo(path).Length > 64 * 1024 ? "" : File.ReadAllText(path); }
        catch (Exception) { return ""; }
    }

    private const string SecretFlagNames = @"--?(?:password|passwd|(?:access[-_]?|auth[-_]?|api[-_]?)?token|api[-_]?key|(?:client[-_]?)?secret)";
    private static readonly Regex SecretFlag = new(@"^(" + SecretFlagNames + @"(?:=))(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    /// <summary>A secret flag on its own: the next argument is its value (the two-argument form, "--token VALUE").</summary>
    private static readonly Regex SecretFlagAlone = new("^" + SecretFlagNames + "$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The values of the request's secret environment variables (<see cref="ProcessRequest.SecretEnvironmentNames"/>), so they can be masked.</summary>
    private static IReadOnlyList<string> SecretValues(ProcessRequest request) =>
        request.Environment is null ? [] : request.SecretEnvironmentNames
            .Select(name => request.Environment.TryGetValue(name, out var value) ? value : null)
            .OfType<string>().Where(value => value.Length >= 4).Distinct(StringComparer.Ordinal).OrderByDescending(value => value.Length).ToList();

    /// <summary>
    /// Human-readable command with secrets removed and long values shortened. A secret flag's value is masked in both forms ("--token=VALUE"
    /// and "--token VALUE"), whatever the value looks like, and so is any argument text equal to one of <paramref name="secretValues"/>.
    /// </summary>
    public static string DescribeCommand(string fileName, IEnumerable<string> arguments, IReadOnlyCollection<string>? secretValues = null)
    {
        var parts = new List<string> { Path.GetFileName(fileName) };
        var maskNext = false;
        foreach (var argument in arguments)
        {
            if (maskNext) { maskNext = false; parts.Add("<redacted>"); continue; }
            maskNext = SecretFlagAlone.IsMatch(argument);
            var text = argument;
            foreach (var secret in secretValues ?? []) text = text.Replace(secret, "<redacted>", StringComparison.Ordinal);
            var safe = SecretFlag.Replace(Redactor.Redact(text), "$1<redacted>");
            safe = Redactor.RedactPaths(safe);
            if (safe.Length > 160) safe = safe[..157] + "...";
            parts.Add(safe.Length == 0 || safe.IndexOfAny([' ', '"']) >= 0 ? "\"" + safe.Replace("\"", "\\\"") + "\"" : safe);
        }
        return string.Join(' ', parts);
    }

    private sealed class CappedBuffer(int maxChars)
    {
        private readonly StringBuilder _builder = new();
        private readonly object _lock = new();
        public bool Truncated { get; private set; }

        public void AppendLine(string line)
        {
            lock (_lock)
            {
                if (_builder.Length + line.Length + 1 > maxChars) { Truncated = true; return; }
                _builder.Append(line).Append('\n');
            }
        }

        public override string ToString() { lock (_lock) { return _builder.ToString(); } }
    }
}
