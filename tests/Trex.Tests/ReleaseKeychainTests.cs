using System.Diagnostics;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// Work order item 8: the macOS build imported the Developer ID identity into a keychain in RUNNER_TEMP and made it the
/// user's only search-list entry, but nothing removed it. On a self-hosted runner the private key stayed on disk for
/// every later job. The job's last step must delete it and restore the previous search list, even when the build fails.
/// </summary>
public sealed class ReleaseKeychainTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trex-keychain-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void The_build_job_removes_the_signing_keychain_last_and_always()
    {
        var workflow = Workflow();
        var import = workflow.IndexOf("- name: Import macOS signing certificate", StringComparison.Ordinal);
        var build = workflow.IndexOf("- name: Build, test and package", StringComparison.Ordinal);
        var cleanup = workflow.IndexOf("- name: Remove macOS signing keychain", StringComparison.Ordinal);
        var smoke = workflow.IndexOf("\n  smoke:", StringComparison.Ordinal);
        Assert.True(import > 0 && import < build && build < cleanup && cleanup < smoke);
        Assert.Contains("if: always() && runner.os == 'macOS' && env.HAS_MAC_CERT == 'true'", workflow[cleanup..smoke]);
        Assert.Contains("security delete-keychain \"$keychain\"", workflow[cleanup..smoke]);
        // The build step still finds the keychain: the import step does not delete it on exit.
        Assert.Contains("trap 'rm -f \"$RUNNER_TEMP/cert.p12\"' EXIT", workflow[import..build]);
    }

    [CoreutilsBashFact]
    public void After_import_and_cleanup_no_keychain_file_remains_and_the_search_list_is_restored()
    {
        var temp = Directory.CreateDirectory(Path.Combine(_root, "runner-temp")).FullName.Replace('\\', '/');
        var bin = Directory.CreateDirectory(Path.Combine(_root, "bin")).FullName;
        var state = Path.Combine(_root, "search-list.txt").Replace('\\', '/');
        File.WriteAllText(state, "/Users/runner/Library/Keychains/login.keychain-db\n/Library/Keychains/System.keychain\n");
        // A stand-in for macOS `security` that keeps the user search list in a file and the keychain as a file.
        File.WriteAllText(Path.Combine(bin, "security"), """
            #!/bin/bash
            state="$SECURITY_STATE"
            case "$1" in
              list-keychains)
                if [ "$4" = "-s" ]; then shift 4; printf '%s\n' "$@" > "$state"; else sed 's/.*/    "&"/' "$state"; fi ;;
              create-keychain) touch "$4-db" ;;
              delete-keychain) rm -f "$2" "$2-db"; grep -vF "$2" "$state" > "$state.new"; mv "$state.new" "$state" ;;
              *) ;;
            esac
            """.Replace("\r", ""));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(bin, "security"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Bash(bin, temp, state, Step("Import macOS signing certificate"));
        Assert.True(File.Exists(Path.Combine(temp, "trex.keychain-db")));
        Assert.Equal([temp + "/trex.keychain"], File.ReadAllLines(state));

        Bash(bin, temp, state, Step("Remove macOS signing keychain"));
        Assert.Empty(Directory.GetFiles(temp));
        Assert.Equal(["/Users/runner/Library/Keychains/login.keychain-db", "/Library/Keychains/System.keychain"], File.ReadAllLines(state));
    }

    private static string Workflow()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, ".github", "workflows", "release.yml")).Replace("\r", "");
    }

    /// <summary>The <c>run: |</c> block of the named step, without the YAML indentation.</summary>
    private static string Step(string name)
    {
        var lines = Workflow().Split('\n');
        var at = Array.FindIndex(lines, line => line.Trim() == "- name: " + name);
        var run = Array.FindIndex(lines, at, line => line.Trim() == "run: |");
        var indent = lines[run + 1].Length - lines[run + 1].TrimStart().Length;
        var body = lines.Skip(run + 1).TakeWhile(line => line.Length == 0 || line.Length - line.TrimStart().Length >= indent);
        return string.Join('\n', body.Select(line => line.Length >= indent ? line[indent..] : "")) + "\n";
    }

    private void Bash(string bin, string runnerTemp, string state, string script)
    {
        var start = new ProcessStartInfo(CoreutilsBashFactAttribute.Bash!) { WorkingDirectory = _root, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-ec");
        start.ArgumentList.Add($"export PATH=\"$(cygpath -u '{bin}' 2>/dev/null || echo '{bin}'):$PATH\"\n" + script);
        start.Environment["RUNNER_TEMP"] = runnerTemp;
        start.Environment["SECURITY_STATE"] = state;
        start.Environment["MACOS_CERT_P12_BASE64"] = Convert.ToBase64String("placeholder"u8.ToArray());
        start.Environment["MACOS_CERT_PASSWORD"] = "placeholder";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(30_000));
        Assert.True(process.ExitCode == 0, output.Result + error.Result);
    }
}
