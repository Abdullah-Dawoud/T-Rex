using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Trex.Core.Installs;
using Trex.Core.Integrations;
using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// H1: everything T-Rex installs from its catalog is pinned to exact content. pip runs with --require-hashes, npm runs npm ci with
/// --ignore-scripts from a shipped lock, winget gets an exact version and skills an exact commit. The content hash covers what is downloaded.
/// </summary>
public sealed class PinnedInstallTests
{
    private static IntegrationEntry Fixture(string id) => new()
    {
        Id = id, Name = id, Repository = "test/" + id, Category = "Test", Kind = IntegrationKind.CliTool, Description = "fixture", License = "MIT",
        Install = IntegrationInstall.Command,
    };

    [Fact]
    public void Every_catalog_entry_T_Rex_installs_by_itself_is_pinned_to_exact_content()
    {
        var managed = IntegrationCatalog.All.Where(entry => entry.Install == IntegrationInstall.Command && entry.Managed).ToList();
        Assert.NotEmpty(managed);
        foreach (var entry in managed) Assert.Null(IntegrationPins.Problem(entry));
        foreach (var entry in managed.Where(entry => entry.PipPackage.Length > 0))
        {
            var top = Assert.Single(IntegrationPins.PipRequirements(entry.PipRequirements), item => item.Name == IntegrationPins.NormalizeName(entry.PipPackage));
            Assert.StartsWith(entry.PipPackage + "==" + entry.PipVersion, top.Spec);
        }
        foreach (var entry in managed.Where(entry => entry.SkillFolders.Count > 0)) Assert.Matches("^[0-9a-f]{40}$", entry.SkillRef);
        foreach (var entry in managed.Where(entry => entry.WingetId.Length > 0)) Assert.NotEmpty(entry.WingetVersion);
    }

    [Fact]
    public void The_PyPI_name_agent_reach_is_never_installed_because_it_belongs_to_a_different_project()
    {
        var entry = IntegrationCatalog.Get("agent-reach")!;
        Assert.Equal(IntegrationInstall.Guided, entry.Install);
        Assert.Empty(entry.PipPackage);
    }

    [Fact]
    public void Pip_and_npm_run_only_in_their_pinned_modes()
    {
        var pip = ManagedRuntimes.PipArguments("r.txt", "report.json");
        Assert.Contains("--require-hashes", pip);
        Assert.Contains("--no-deps", pip);
        Assert.Equal("r.txt", pip[pip.ToList().IndexOf("-r") + 1]);
        var npm = ManagedRuntimes.NpmArguments("prefix");
        Assert.Equal("ci", npm[0]);
        Assert.Contains("--ignore-scripts", npm);
        Assert.DoesNotContain("install", npm);
    }

    [Theory]
    [InlineData("pip-bare")]
    [InlineData("pip-unhashed")]
    [InlineData("pip-range")]
    [InlineData("npm-range")]
    [InlineData("npm-no-integrity")]
    [InlineData("winget-no-version")]
    [InlineData("skill-branch")]
    public async Task An_unpinned_entry_is_refused_before_anything_runs(string kind)
    {
        var entry = kind switch
        {
            "pip-bare" => Fixture(kind) with { PipPackage = "requests" },
            "pip-unhashed" => Fixture(kind) with { PipPackage = "requests", PipRequirements = "requests==2.32.3\n" },
            "pip-range" => Fixture(kind) with { PipPackage = "requests", PipRequirements = "requests>=2 --hash=sha256:" + new string('a', 64) + "\n" },
            "npm-range" => Fixture(kind) with { NpmPackages = ["x"], NpmManifest = """{"dependencies":{"x":"^1.0.0"}}""", NpmLock = """{"packages":{"node_modules/x":{"version":"1.0.0","integrity":"sha512-a"}}}""" },
            "npm-no-integrity" => Fixture(kind) with { NpmPackages = ["x"], NpmManifest = """{"dependencies":{"x":"1.0.0"}}""", NpmLock = """{"packages":{"node_modules/x":{"version":"1.0.0","resolved":"https://registry.npmjs.org/x/-/x-1.0.0.tgz"}}}""" },
            "winget-no-version" => Fixture(kind) with { WingetId = "Some.Program" },
            _ => Fixture(kind) with { SkillFolders = ["skills/a"], SkillRef = "main" },
        };
        Assert.NotNull(IntegrationPins.Problem(entry));
        using var box = new Sandbox("unpinned");
        var result = await box.Core().Integrations.InstallAsync(entry, null, default);
        Assert.False(result.Succeeded);
        Assert.StartsWith("Not installed.", result.Message);
        Assert.Null(box.Core().Integrations.Jobs.Get(entry.Id));
    }

    [Fact]
    public void The_content_hash_changes_when_any_pinned_file_hash_changes()
    {
        var entry = IntegrationCatalog.Get("moviepy")!;
        var original = CatalogIntegrationInstall.DefinitionHash(entry);
        var firstHash = IntegrationPins.PipRequirements(entry.PipRequirements).First().Hashes.First();
        var tampered = entry with { PipRequirements = entry.PipRequirements.Replace(firstHash, new string('0', 64)) };
        Assert.NotEqual(original, CatalogIntegrationInstall.DefinitionHash(tampered));

        var npm = IntegrationCatalog.Get("editly")!;
        var integrity = IntegrationPins.NpmLockPackages(npm.NpmLock).Values.First(package => package.Integrity.Length > 0).Integrity;
        Assert.NotEqual(CatalogIntegrationInstall.DefinitionHash(npm), CatalogIntegrationInstall.DefinitionHash(npm with { NpmLock = npm.NpmLock.Replace(integrity, "sha512-tampered") }));
    }

    [Fact]
    public void The_install_dialog_shows_the_exact_pin_not_the_word_catalog()
    {
        Assert.Equal("moviepy==2.2.1", IntegrationPins.Pin(IntegrationCatalog.Get("moviepy")!));
        Assert.Equal("10b5cd071dbddba63e0cf14f651a0dea529eae53", IntegrationPins.Pin(IntegrationCatalog.Get("remotion-skills")!));
        Assert.Contains("editly@0.14.2", IntegrationPins.Pin(IntegrationCatalog.Get("editly")!));
    }

    private static string Report(string name, string sha) =>
        "{\"install\":[{\"metadata\":{\"name\":\"" + name + "\",\"version\":\"1.0\"},\"download_info\":{\"url\":\"x\",\"archive_info\":{\"hashes\":{\"sha256\":\"" + sha + "\"}}}}]}";

    [Fact]
    public void A_pip_download_whose_hash_is_not_pinned_or_a_package_that_is_not_pinned_fails_the_install()
    {
        var good = new string('a', 64);
        var pinned = IntegrationPins.PipRequirements("demo_pkg==1.0 \\\n    --hash=sha256:" + good + "\n");
        ManagedRuntimes.VerifyPipReport(pinned, Report("Demo-Pkg", good));
        Assert.Throws<ManagedInstallException>(() => ManagedRuntimes.VerifyPipReport(pinned, Report("demo_pkg", new string('b', 64))));
        Assert.Throws<ManagedInstallException>(() => ManagedRuntimes.VerifyPipReport(pinned, Report("other", good)));
        Assert.Throws<ManagedInstallException>(() => ManagedRuntimes.VerifyPipReport(pinned, ""));
    }

    [Fact]
    public void An_npm_package_that_differs_from_the_lock_fails_the_install()
    {
        var pinned = IntegrationPins.NpmLockPackages("""{"packages":{"":{},"node_modules/x":{"version":"1.0.0","integrity":"sha512-good"}}}""");
        ManagedRuntimes.VerifyNpmInstall(pinned, """{"packages":{"node_modules/x":{"version":"1.0.0","integrity":"sha512-good"}}}""");
        Assert.Throws<ManagedInstallException>(() => ManagedRuntimes.VerifyNpmInstall(pinned, """{"packages":{"node_modules/x":{"version":"1.0.0","integrity":"sha512-evil"}}}"""));
        Assert.Throws<ManagedInstallException>(() => ManagedRuntimes.VerifyNpmInstall(pinned, """{"packages":{"node_modules/x":{"version":"1.0.1","integrity":"sha512-good"}}}"""));
        Assert.Throws<ManagedInstallException>(() => ManagedRuntimes.VerifyNpmInstall(pinned, """{"packages":{"node_modules/x":{"version":"1.0.0","integrity":"sha512-good"},"node_modules/extra":{"version":"1.0.0"}}}"""));
        Assert.Throws<ManagedInstallException>(() => ManagedRuntimes.VerifyNpmInstall(pinned, ""));
    }

    private static string Wheel(string directory, string module)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{module}-1.0-py3-none-any.whl");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string text) { using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)); writer.Write(text); }
        Add($"{module}/__init__.py", "VALUE = 1\n");
        Add($"{module}-1.0.dist-info/METADATA", $"Metadata-Version: 2.1\nName: {module}\nVersion: 1.0\n");
        Add($"{module}-1.0.dist-info/WHEEL", "Wheel-Version: 1.0\nGenerator: test\nRoot-Is-Purelib: true\nTag: py3-none-any\n");
        Add($"{module}-1.0.dist-info/RECORD", $"{module}/__init__.py,,\n{module}-1.0.dist-info/METADATA,,\n{module}-1.0.dist-info/WHEEL,,\n{module}-1.0.dist-info/RECORD,,\n");
        return path;
    }

    [Fact]
    public async Task Pip_refuses_a_real_file_whose_SHA256_does_not_match_the_pin_and_accepts_the_right_one()
    {
        using var box = new Sandbox("pip-hash");
        if (box.Platform.FindExecutable("python") is null) return; // needs Python 3 (developer machines and CI have it)
        var wheel = Wheel(Path.Combine(box.Root, "wheels"), "trexpin_pkg");
        var runtimes = new ManagedRuntimes(box.Platform, new ProcessRunner(box.Platform));
        var wrong = ManagedToolsTests.Requirement(wheel, new string('0', 64));
        var error = await Assert.ThrowsAsync<ManagedInstallException>(() => runtimes.PipInstallAsync("pin-test", wrong, _ => { }, default));
        Assert.Contains("pip failed", error.Message);
        var right = ManagedToolsTests.Requirement(wheel);
        var used = await runtimes.PipInstallAsync("pin-test", right, _ => { }, default);
        Assert.Equal(IntegrationPins.Normalize(right), used);
    }

    /// <summary>A local npm package packed to a tarball, with package.json and a lock that pin it by integrity.</summary>
    internal static async Task<(string Manifest, string Lock)> NpmFixtureAsync(Sandbox box)
    {
        var npm = box.Platform.FindExecutable("npm")!;
        var package = Path.Combine(box.Root, "npm-fixture");
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, "package.json"), """{"name":"trexdemo-cli","version":"1.0.0","bin":{"trexdemo-cli":"cli.js"}}""");
        File.WriteAllText(Path.Combine(package, "cli.js"), "#!/usr/bin/env node\nconsole.log('ok');\n");
        var runner = new ProcessRunner(box.Platform);
        var packed = await runner.RunAsync(new ProcessRequest { FileName = npm, Arguments = ["pack", "--pack-destination", box.Root], WorkingDirectory = package, Environment = box.Platform.ChildEnvironment() }, default);
        Assert.True(packed.Succeeded, packed.Stderr);
        var tarball = Path.Combine(box.Root, "trexdemo-cli-1.0.0.tgz");
        var integrity = "sha512-" + Convert.ToBase64String(SHA512.HashData(File.ReadAllBytes(tarball)));
        var resolved = new Uri(tarball).AbsoluteUri;
        var manifest = "{\"name\":\"pin\",\"private\":true,\"dependencies\":{\"trexdemo-cli\":\"" + "file:" + tarball.Replace('\\', '/') + "\"}}";
        var lockJson = new JsonObject
        {
            ["name"] = "pin", ["lockfileVersion"] = 3, ["requires"] = true,
            ["packages"] = new JsonObject
            {
                [""] = new JsonObject { ["name"] = "pin", ["dependencies"] = new JsonObject { ["trexdemo-cli"] = "file:" + tarball.Replace('\\', '/') } },
                ["node_modules/trexdemo-cli"] = new JsonObject { ["version"] = "1.0.0", ["resolved"] = "file:" + tarball.Replace('\\', '/'), ["integrity"] = integrity, ["bin"] = new JsonObject { ["trexdemo-cli"] = "cli.js" } },
            },
        }.ToJsonString();
        _ = resolved;
        return (manifest, lockJson);
    }

    [Fact]
    public async Task A_lock_that_resolves_outside_the_npm_registry_is_refused_because_npm_does_not_check_its_integrity()
    {
        // Measured: npm ci installs a file: tarball even when the lock's integrity is wrong. So only registry sources are accepted.
        using var box = new Sandbox("npm-source");
        string manifest, lockJson;
        if (box.Platform.FindExecutable("npm") is null)
        {
            manifest = """{"dependencies":{"x":"1.0.0"}}""";
            lockJson = """{"packages":{"node_modules/x":{"version":"1.0.0","resolved":"file:x.tgz","integrity":"sha512-a"}}}""";
        }
        else (manifest, lockJson) = await NpmFixtureAsync(box);
        _ = manifest;
        var entry = Fixture("npm-file") with { NpmPackages = ["trexdemo-cli"], NpmManifest = """{"dependencies":{"trexdemo-cli":"1.0.0"}}""", NpmLock = lockJson };
        Assert.Contains("npm registry", IntegrationPins.Problem(entry));
        var registry = entry with { NpmLock = """{"packages":{"node_modules/trexdemo-cli":{"version":"1.0.0","resolved":"https://registry.npmjs.org/trexdemo-cli/-/trexdemo-cli-1.0.0.tgz","integrity":"sha512-a"}}}""" };
        Assert.Null(IntegrationPins.Problem(registry));
        var result = await box.Core().Integrations.InstallAsync(entry, null, default);
        Assert.StartsWith("Not installed.", result.Message);
    }
}
