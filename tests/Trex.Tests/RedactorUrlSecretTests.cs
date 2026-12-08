using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// A live secret inside a URL reaches logs, session exports and shared diagnostics as easily as a key on its own line. Both shapes are masked,
/// and <see cref="Redactor.ForSharing"/> inherits the rule.
/// </summary>
public sealed class RedactorUrlSecretTests
{
    [Fact]
    public void The_password_in_a_url_is_masked_and_the_username_stays_readable()
    {
        var masked = Redactor.Redact("Connecting to postgres://admin:Pa55w0rd!@db.example.com:5432/app now");
        Assert.DoesNotContain("Pa55w0rd!", masked);
        Assert.Contains("postgres://admin:[REDACTED]@db.example.com:5432/app", masked);
    }

    [Theory]
    [InlineData("token")]
    [InlineData("api_key")]
    [InlineData("access_token")]
    [InlineData("key")]
    [InlineData("secret")]
    [InlineData("sig")]
    [InlineData("signature")]
    [InlineData("password")]
    [InlineData("auth")]
    public void A_query_value_named_like_a_secret_is_masked(string name)
    {
        var masked = Redactor.Redact($"https://hooks.example.com/notify?{name}=live-value-9f2b&other=1");
        Assert.DoesNotContain("live-value-9f2b", masked);
        Assert.Contains($"{name}=[REDACTED]", masked);
        Assert.Contains("other=1", masked);
    }

    [Fact]
    public void An_ordinary_url_is_left_alone()
    {
        var text = "See https://example.com/docs?page=2 for the guide.";
        Assert.Equal(text, Redactor.Redact(text));
    }

    [Fact]
    public void Shared_text_masks_url_secrets_and_paths_together()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var shared = Redactor.ForSharing($"failed: https://svc:hunter2@internal.example.com/x?sig=abc123 at {home}/work");
        Assert.DoesNotContain("hunter2", shared);
        Assert.DoesNotContain("abc123", shared);
        if (home.Length > 0) Assert.DoesNotContain(home, shared);
    }
}
