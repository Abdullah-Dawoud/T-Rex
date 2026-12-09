using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// The feed showed the person raw shell: redirections, chained programs and a full sandbox path, formatted exactly like a
/// command that succeeded. A line now says what the command did to the project, and never prints the sandbox path.
/// </summary>
public sealed class PlainCommandTests
{
    private const string Root = "/home/sandbox/trex-demo";

    [Fact]
    public void A_listing_reads_as_reading_the_folder_and_never_shows_the_sandbox_path()
    {
        var text = HomeLiveView.PlainCommand($"ls -d {Root} 2>&1; ls -la {Root} 2>&1", Root);
        Assert.Equal("Read the project folder", text);
        Assert.DoesNotContain("/home", text);
    }

    [Fact]
    public void A_chain_of_checks_names_the_file_and_not_the_programs()
    {
        var text = HomeLiveView.PlainCommand($"cd {Root} && ls -l q3.txt && wc -l -c q3.txt && cat -A q3.txt && od -An -tx1 q3.txt && sha256sum q3.txt", Root);
        Assert.Equal("Checked q3.txt", text);
        Assert.DoesNotContain("sha256sum", text);
    }

    [Fact]
    public void A_write_names_the_file_it_wrote()
    {
        Assert.Equal("Wrote q3.txt", HomeLiveView.PlainCommand("printf 'hello from trex\\n' > q3.txt", Root));
        Assert.Equal("Wrote q1.txt", HomeLiveView.PlainCommand("echo hello > /home/sandbox/trex-demo/q1.txt", Root));
    }

    [Fact]
    public void A_test_run_says_it_ran_the_tests_and_an_unknown_program_says_so()
    {
        Assert.Equal("Ran the tests", HomeLiveView.PlainCommand("dotnet test Trex.slnx", Root));
        Assert.Equal("Ran a command", HomeLiveView.PlainCommand("mytool --flag", Root));
    }
}
