using Trex.Core.Connections;
using Xunit;

namespace Trex.Tests;

/// <summary>
/// T-Rex's own Python packages install into a private environment. That environment used to be created without naming an interpreter, so uv took
/// whatever python the machine had: on a 3.10 machine cisco-ai-skill-scanner 2.3.2 (which needs >=3.11,<3.15) died inside uv's resolver with
/// nothing a person could act on, and only graphifyy carried an exception. These tests pin the rule rather than a lucky install.
/// </summary>
public sealed class ManagedPythonInstallTests
{
    [Fact]
    public void Every_managed_python_install_names_the_interpreter_it_uses()
    {
        var arguments = ManagedPackages.VenvArguments("/tmp/venv");
        Assert.Equal(["venv", "/tmp/venv", "--quiet", "--python", ManagedPythonLock.PythonSpec], arguments);
    }

    [Fact]
    public void The_interpreter_t_rex_provides_supports_the_packages_it_installs()
    {
        // The floor is the newer interpreter a person's machine may not have (cisco-ai-skill-scanner needs 3.11); the ceiling keeps out packages
        // that refuse 3.15 and later.
        Assert.Equal(">=3.11,<3.15", ManagedPythonLock.PythonSpec);
    }

    [Fact]
    public void A_failed_install_says_which_python_t_rex_used()
    {
        var lead = ManagedPackages.PythonFailureLead("3.10.12");
        Assert.Contains("could not provide", lead);
        Assert.Contains("Python 3.10.12", lead);
    }
}
