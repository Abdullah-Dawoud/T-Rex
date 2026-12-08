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

    [Theory]
    [InlineData("AWS_SECRET_ACCESS_KEY=wJalrXUtnFEMIK7MDENGbPxRfiCY", "wJalrXUtnFEMIK7MDENGbPxRfiCY")]
    [InlineData("OPENAI_API_KEY=abc123def456ghi", "abc123def456ghi")]
    [InlineData("GITHUB_TOKEN=tok998877665544", "tok998877665544")]
    [InlineData("DB_PASSWORD=hunter2hunter2", "hunter2hunter2")]
    [InlineData("AZURE_CLIENT_CREDENTIALS=zzz111yyy222", "zzz111yyy222")]
    [InlineData("export SERVICE_TOKEN=\"tok-998877\"", "tok-998877")]
    public void An_env_line_naming_a_secret_is_masked_and_its_name_stays_readable(string line, string value)
    {
        var masked = Redactor.Redact("loaded " + line + " now");
        Assert.DoesNotContain(value, masked);
        Assert.Contains("[REDACTED]", masked);
        Assert.Contains(line.Split(['=', ' '])[0], masked);
    }

    [Fact]
    public void An_ordinary_line_that_merely_contains_a_word_like_key_is_left_alone()
    {
        foreach (var text in new[] { "monkey: bananas please", "the key: index.html", "See https://example.com/docs?page=2 for the guide." })
            Assert.Equal(text, Redactor.Redact(text));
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
