using Trex.Core.Skills;

namespace Trex.Tests;

/// <summary>
/// An entry that connects by signing in has to read as not connected until a token is stored, or the connection wizard skips the sign-in for it.
/// No catalogue entry declares a sign-in yet, so these take a real hosted entry (linear-mcp, an http server) and declare the sign-in on a copy of it.
/// The wizard's sign-in branch is entered when the entry declares OAuth, is an http server, and HasAccountKey is false: the first two are asserted
/// here, the third is the subject. The wizard window itself is not driven here.
/// </summary>
public sealed class McpOAuthReachabilityTests
{
    /// <summary>
    /// The name the token is stored under, worked out here rather than by calling the helper the fix adds: the test has to compile on the tip
    /// before the fix so it can fail there, and a call to a method that only exists after the fix cannot do that.
    /// </summary>
    private static string SecretName(SkillAuth auth) => auth.Secret.Length > 0 ? auth.Secret : "MCP_ACCESS_TOKEN";

    private static SkillManifest HostedWithSignIn(SkillAuthType type)
    {
        var manifest = SkillManager.BuiltInCatalog().Skills.Single(skill => skill.Id == "linear-mcp");
        manifest.Auth!.Type = type;
        manifest.Auth.OAuth = new SkillOAuth { Scopes = ["read"] };
        Assert.Equal("http", manifest.Mcp!.Transport);
        return manifest;
    }

    [Theory]
    [InlineData(SkillAuthType.None)]
    [InlineData(SkillAuthType.ApiKey)]
    public void An_entry_that_declares_a_sign_in_is_not_connected_until_a_token_is_stored(SkillAuthType type)
    {
        using var sandbox = new Sandbox("oauth-reach-" + type);
        var manager = new SkillManager(sandbox.Platform);
        var manifest = HostedWithSignIn(type);

        Assert.False(manager.HasAccountKey(manifest.Id, manifest), "Nobody has signed in, so the sign-in step must still be offered.");

        manager.SetSecret(manifest.Id, SecretName(manifest.Auth!), "token-from-the-provider");
        Assert.True(manager.HasAccountKey(manifest.Id, manifest));
    }

    [Fact]
    public void A_sign_in_that_names_no_secret_is_stored_and_read_under_the_shared_access_token_name()
    {
        using var sandbox = new Sandbox("oauth-reach-default-name");
        var manager = new SkillManager(sandbox.Platform);
        var manifest = HostedWithSignIn(SkillAuthType.None);
        manifest.Auth!.Secret = "";

        Assert.Equal("MCP_ACCESS_TOKEN", SecretName(manifest.Auth));
        Assert.False(manager.HasAccountKey(manifest.Id, manifest));
        manager.SetSecret(manifest.Id, SecretName(manifest.Auth), "token");
        Assert.True(manager.HasAccountKey(manifest.Id, manifest));
    }

    [Fact]
    public void An_entry_with_no_account_still_reads_as_connected()
    {
        using var sandbox = new Sandbox("oauth-reach-no-account");
        var manager = new SkillManager(sandbox.Platform);
        var manifest = SkillManager.BuiltInCatalog().Skills.First(skill => skill.Auth is null);

        Assert.True(manager.HasAccountKey(manifest.Id, manifest));
    }
}
