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
        var arguments = ManagedPackages.VenvArguments("/tmp/venv", ManagedPythonLock.PythonSpec);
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
    public void An_entry_may_narrow_or_widen_the_interpreter_it_asks_for()
    {
        // The default is a value, not a constant: an entry that needs 3.12 says so on its own PackageRef, and the installer uses what it is handed.
        var narrow = new PackageRef("pypi", "some-package", "1.0.0", "some-package", []) { Python = ">=3.12,<3.13" };
        Assert.Equal(">=3.12,<3.13", narrow.PythonSpec);
        Assert.Equal(ManagedPythonLock.PythonSpec, new PackageRef("pypi", "other-package", "1.0.0", "other-package", []).PythonSpec);
        Assert.Equal(["venv", "/tmp/venv", "--quiet", "--python", ">=3.12,<3.13"], ManagedPackages.VenvArguments("/tmp/venv", narrow.PythonSpec));
    }

    [Fact]
    public void Graphify_carries_its_own_extra_and_script_instead_of_the_installer_knowing_them()
    {
        // A package name inside the installer is the shape that produced the carve-out. Graphify's spec and its second console script are its own data.
        var package = GraphifyExtension.Package;
        Assert.Equal("graphifyy[mcp]==" + GraphifyExtension.Version, package.Spec);
        Assert.Contains("graphify-mcp", package.RequiredScripts);
        Assert.Equal(ManagedPythonLock.PythonSpec, package.PythonSpec);
    }

    [Fact]
    public void A_failed_install_says_which_python_t_rex_used()
    {
        var lead = ManagedPackages.PythonFailureLead("3.10.12");
        Assert.Contains("could not provide", lead);
        Assert.Contains("Python 3.10.12", lead);
    }
}
