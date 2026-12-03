using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Trex.Core;
using Trex.Core.Updates;

namespace Trex.Tests;

/// <summary>
/// P2B: release package names. The fixture is a copy of the real published v2.6.10 release (asset list and SHA256SUMS.txt from GitHub);
/// only the release notes were left out.
/// </summary>
public sealed class ReleaseNamesTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static JsonObject Release() => JsonNode.Parse(File.ReadAllText(Fixture("release-v2.6.10.json")))!.AsObject();

    private static JsonElement Element(JsonObject release) => JsonSerializer.SerializeToElement(release);

    private static JsonArray Assets(JsonObject release) => release["assets"]!.AsArray();

    private static void Remove(JsonObject release, Func<string, bool> name)
    {
        foreach (var asset in Assets(release).Where(asset => name(asset!["name"]!.GetValue<string>())).ToList()) Assets(release).Remove(asset);
    }

    private static void Add(JsonObject release, string name) =>
        Assets(release).Add(new JsonObject { ["name"] = name, ["size"] = 1, ["browser_download_url"] = $"https://github.com/Abdullah-Dawoud/T-rex/releases/download/v2.6.10/{name}" });

    [Theory]
    [InlineData("win-x64", "trex-2.6.10-win-x64.zip")]
    [InlineData("win-arm64", "trex-2.6.10-win-arm64.zip")]
    [InlineData("osx-arm64", "trex-2.6.10-osx-arm64.zip")]
    [InlineData("osx-x64", "trex-2.6.10-osx-x64.zip")]
    [InlineData("linux-x64", "trex-2.6.10-linux-x64.tar.gz")]
    [InlineData("linux-arm64", "trex-2.6.10-linux-arm64.tar.gz")]
    public void Every_runtime_finds_its_exact_current_package_in_the_real_release(string runtimeId, string expected)
    {
        var info = UpdateService.Evaluate(Element(Release()), "2.6.9", runtimeId);
        Assert.True(info.Available);
        Assert.Equal(expected, info.Package!.Name);
        Assert.Equal("T-Rex 2.6.10 is available.", info.Message);
        Assert.NotNull(UpdateService.ExpectedHash(File.ReadAllText(Fixture("release-v2.6.10-SHA256SUMS.txt")), info.Package.Name));
    }

    [Theory]
    [InlineData("agex-2.6.10-win-x64.zip")]
    [InlineData("T-Rex-win-x64.zip")]
    [InlineData("trex-win-x64.zip")]
    [InlineData("trex-2.6.10-windows-x64.zip")]
    [InlineData("TREX-2.6.10-WIN-AMD64.ZIP")]
    [InlineData("t-rex-2.6.10-windows-amd64.zip")]
    public void A_win_x64_package_under_another_name_is_still_found(string variant)
    {
        var release = Release();
        Remove(release, name => name.Contains("win-x64", StringComparison.OrdinalIgnoreCase));
        Add(release, variant);
        var info = UpdateService.Evaluate(Element(release), "2.6.9", "win-x64");
        Assert.True(info.Available);
        Assert.Equal(variant, info.Package!.Name);
    }

    [Fact]
    public void The_exact_current_name_is_preferred_over_every_other_spelling()
    {
        var release = Release();
        Add(release, "agex-2.6.10-win-x64.zip");
        Add(release, "trex-2.6.10-windows-x64.zip");
        Assert.Equal("trex-2.6.10-win-x64.zip", UpdateService.Evaluate(Element(release), "2.6.9", "win-x64").Package!.Name);
        Assert.Equal("trex-2.6.10-win-x64.zip", ReleaseRuntimes.CandidateNames("2.6.10", "win-x64")[0]);
    }

    [Fact]
    public void A_package_of_another_format_or_processor_is_never_taken()
    {
        var release = Release();
        Remove(release, name => name.Contains("osx-arm64", StringComparison.OrdinalIgnoreCase));
        // T-Rex-macos-arm64.tar.gz is a repacked .app, not the updater's archive; win-arm64 is another processor.
        var mac = UpdateService.Evaluate(Element(release), "2.6.9", "osx-arm64");
        Assert.Null(mac.Package);
        Assert.False(mac.Available);
        Remove(release, name => name.Contains("win-x64", StringComparison.OrdinalIgnoreCase));
        Assert.Null(UpdateService.Evaluate(Element(release), "2.6.9", "win-x64").Package);
    }

    [Fact]
    public void When_nothing_matches_the_user_gets_a_plain_message_with_the_download_page_and_no_update()
    {
        var release = Release();
        Remove(release, name => name.Contains("win-x64", StringComparison.OrdinalIgnoreCase));
        var info = UpdateService.Evaluate(Element(release), "2.6.9", "win-x64");
        Assert.False(info.Available);
        Assert.Equal("The new version is not available yet for 64-bit Windows. You can download it manually: https://github.com/Abdullah-Dawoud/T-rex/releases/tag/v2.6.10", info.Message);
        Assert.Equal("https://github.com/Abdullah-Dawoud/T-rex/releases/tag/v2.6.10", info.ManualDownloadUrl);
        // Runtime id and asset names belong in the log, not the message.
        Assert.DoesNotContain("win-x64", info.Message);
        Assert.DoesNotContain(".zip", info.Message);
    }

    [Fact]
    public async Task The_check_logs_the_runtime_id_and_the_asset_names_when_nothing_matches()
    {
        using var sandbox = new Sandbox("update-no-package");
        var release = Release();
        Remove(release, name => name.Contains(sandbox.Platform.RuntimeId, StringComparison.OrdinalIgnoreCase));
        release["tag_name"] = "v999.0.0";
        var logs = Path.Combine(sandbox.Root, "update-logs");
        var log = new Trex.Core.Runtime.TrexLog(logs);
        using var http = new HttpClient(new Answer(new JsonArray(release.DeepClone()).ToJsonString()));
        var info = await new UpdateService(sandbox.Platform, log, http).CheckAsync(CancellationToken.None);
        Assert.False(info.Available);
        Assert.StartsWith("The new version is not available yet for ", info.Message);
        var logged = string.Join("\n", Directory.EnumerateFiles(logs, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.Contains("update_no_package", logged);
        Assert.Contains(sandbox.Platform.RuntimeId, logged);
        Assert.Contains("T-Rex-macos-arm64.tar.gz", logged);
    }

    [Fact]
    public void A_pre_release_or_an_unsigned_release_says_so_and_offers_the_download_page()
    {
        var release = Release();
        release["prerelease"] = true;
        Assert.Equal("T-Rex 2.6.10 (pre-release) is available.", UpdateService.Evaluate(Element(release), "2.6.9", "win-x64").Message);
        Remove(release, name => name == "SHA256SUMS.txt.sig");
        var unsigned = UpdateService.Evaluate(Element(release), "2.6.9", "win-x64");
        Assert.False(unsigned.Available);
        Assert.Contains("not signed", unsigned.Message);
        Assert.Contains("https://github.com/Abdullah-Dawoud/T-rex/releases/tag/v2.6.10", unsigned.Message);
    }

    /// <summary>The matching rule of the earlier product's updater (commit 58775f2, Agex.Core UpdateService), copied verbatim in substance.</summary>
    private static string OldPackageName(string version, string runtimeId) =>
        $"agex-{version}-{runtimeId}.{(runtimeId.StartsWith("linux", StringComparison.Ordinal) ? "tar.gz" : "zip")}";

    [Fact]
    public void An_old_install_finds_no_package_in_the_real_release_which_is_the_reported_failure()
    {
        var assets = Assets(Release()).Select(asset => asset!["name"]!.GetValue<string>()).ToList();
        Assert.DoesNotContain(OldPackageName("2.6.10", "win-x64"), assets);
        // /releases/latest, which the old updater calls, skips pre-releases; v2.6.10 is not one, so the old updater reaches it.
        Assert.False(Release()["prerelease"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("win-x64")]
    [InlineData("win-arm64")]
    [InlineData("osx-arm64")]
    [InlineData("osx-x64")]
    [InlineData("linux-x64")]
    [InlineData("linux-arm64")]
    public void An_old_install_finds_its_package_in_a_bridged_release_and_its_checksum_line_verifies(string runtimeId)
    {
        // Names and checksum lines only: the legacy name is a compatibility package on Windows and Linux (InstallerScriptTests runs it)
        // and the same bytes on macOS; SHA256SUMS.txt is made over every file either way.
        var dist = Directory.CreateTempSubdirectory("trex-bridge-").FullName;
        try
        {
            var ext = ReleaseRuntimes.Extension(runtimeId);
            var current = Path.Combine(dist, $"trex-2.6.10-{runtimeId}.{ext}");
            File.WriteAllBytes(current, RandomNumberGenerator.GetBytes(4096));
            foreach (var prefix in TrexInfo.LegacyNames.AssetPrefixes) File.Copy(current, Path.Combine(dist, $"{prefix}-2.6.10-{runtimeId}.{ext}"));
            var sums = string.Join("\n", Directory.EnumerateFiles(dist).Order(StringComparer.Ordinal)
                .Select(file => $"{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant()}  {Path.GetFileName(file)}")) + "\n";

            var oldName = OldPackageName("2.6.10", runtimeId);
            var published = Directory.EnumerateFiles(dist).Select(Path.GetFileName).ToList();
            Assert.Contains(oldName, published);
            // The old updater's checksum lookup is the same as today's ExpectedHash.
            var listed = UpdateService.ExpectedHash(sums, oldName);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(dist, oldName)))).ToLowerInvariant(), listed);
            Assert.Equal(UpdateService.ExpectedHash(sums, Path.GetFileName(current)), listed);
        }
        finally { Directory.Delete(dist, recursive: true); }
    }

    [Fact]
    public void The_release_workflow_publishes_legacy_names_before_the_checksums_and_fails_when_one_is_missing()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Trex.slnx"))) root = root.Parent;
        var workflow = File.ReadAllText(Path.Combine(root!.FullName, ".github", "workflows", "release.yml"));
        var bridge = workflow.IndexOf("tools/release-names.sh bridge", StringComparison.Ordinal);
        var sums = workflow.IndexOf("> SHA256SUMS.txt", StringComparison.Ordinal);
        var check = workflow.IndexOf("tools/release-names.sh check", sums, StringComparison.Ordinal);
        var sign = workflow.IndexOf("sign-release.cs -- sign", StringComparison.Ordinal);
        Assert.True(bridge > 0 && bridge < sums && sums < check && check < sign);
        var script = File.ReadAllText(Path.Combine(root.FullName, "tools", "release-names.sh"));
        foreach (var runtime in ReleaseRuntimes.Table) Assert.Contains(runtime.Id, script);
        foreach (var prefix in TrexInfo.LegacyNames.AssetPrefixes) Assert.Contains($"LEGACY_PREFIXES=\"{prefix}\"", script);
    }

    private sealed class Answer(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) });
    }
}
