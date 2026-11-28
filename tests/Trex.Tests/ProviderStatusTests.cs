using System.Text.Json;
using Trex.Core.Agents;

namespace Trex.Tests;

/// <summary>An agent whose provider refused the account must not look ready (Gemini CLI 0.61.0, IneligibleTierError, exit 55).</summary>
public sealed class ProviderStatusTests
{
    [Fact]
    public void Unusable_account_maps_to_not_working_never_ready_or_sign_in()
    {
        var unusable = new AuthCheck(AuthState.Unusable, "Google refused this account.");
        Assert.Equal(AgentReadiness.InstalledBroken, AgentReadinessText.From(AgentStatus.Supported, unusable));
        Assert.Equal(AgentReadiness.InstalledBroken, AgentReadinessText.From(AgentStatus.Available, unusable));
        Assert.Equal("Account cannot use this agent", AgentReadinessText.Auth(unusable));
        // Unchanged neighbours: signed in is ready and signed out still asks for sign-in.
        Assert.Equal(AgentReadiness.InstalledReady, AgentReadinessText.From(AgentStatus.Supported, new AuthCheck(AuthState.SignedIn)));
        Assert.Equal(AgentReadiness.InstalledAuthRequired, AgentReadinessText.From(AgentStatus.Supported, new AuthCheck(AuthState.SignedOut)));
    }

    [Fact]
    public void A_sign_in_found_only_in_files_is_never_called_ready_until_a_run_confirms_it()
    {
        var fromFiles = CliAgentAdapter.WithConfirmation(new AuthCheck(AuthState.SignedIn, "", "Google account"), verifiedByRun: false);
        Assert.False(fromFiles.Confirmed);
        Assert.Equal(AgentReadiness.InstalledUnverified, AgentReadinessText.From(AgentStatus.Supported, fromFiles));
        Assert.Contains("confirmed after the first successful request", AgentReadinessText.Auth(fromFiles));

        var confirmed = CliAgentAdapter.WithConfirmation(new AuthCheck(AuthState.SignedIn, "", "Google account"), verifiedByRun: true);
        Assert.True(confirmed.Confirmed);
        Assert.Equal(AgentReadiness.InstalledReady, AgentReadinessText.From(AgentStatus.Supported, confirmed));
        Assert.Equal("Signed in", AgentReadinessText.Auth(confirmed));

        // Other states are untouched: a provider status command is already authoritative, and signed out stays signed out.
        Assert.True(CliAgentAdapter.WithConfirmation(new AuthCheck(AuthState.NotRequired), verifiedByRun: false).Confirmed);
        Assert.Equal(AgentReadiness.InstalledAuthRequired, AgentReadinessText.From(AgentStatus.Supported, CliAgentAdapter.WithConfirmation(new AuthCheck(AuthState.SignedOut), false)));
    }

    [Fact]
    public void A_successful_run_confirms_the_sign_in_only_for_that_version_for_two_weeks_and_a_refusal_removes_it()
    {
        using var box = new Sandbox("gemini-verified");
        var adapter = (GeminiCliAdapter)box.Core().Registry.Get("gemini-cli")!;
        var file = Path.Combine(box.Platform.Paths.CacheRoot, "provider-status", "gemini-cli-verified.json");

        Assert.False(adapter.RecentlyVerified("0.61.0"));
        adapter.RecordVerified("0.61.0");
        Assert.True(adapter.RecentlyVerified("0.61.0"));
        Assert.False(adapter.RecentlyVerified("0.62.0")); // an upgrade must prove itself again

        File.WriteAllText(file, JsonSerializer.Serialize(new { version = "0.61.0", at = DateTimeOffset.UtcNow.AddDays(-15) }));
        Assert.False(adapter.RecentlyVerified("0.61.0")); // old proof expires

        adapter.RecordVerified("0.61.0");
        adapter.ClearVerified(); // what a provider refusal does
        Assert.False(adapter.RecentlyVerified("0.61.0"));

        File.WriteAllText(file, "not json");
        Assert.False(adapter.RecentlyVerified("0.61.0")); // a damaged record never counts as proof
    }

    [Fact]
    public async Task Gemini_recorded_refusal_overrides_sign_in_markers_until_the_version_changes_or_it_expires()
    {
        using var box = new Sandbox("gemini-rejection");
        var adapter = (GeminiCliAdapter)box.Core().Registry.Get("gemini-cli")!;
        var file = Path.Combine(box.Platform.Paths.CacheRoot, "provider-status", "gemini-cli-rejected.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);

        Assert.Equal("", adapter.RecentRejection("0.61.0"));

        File.WriteAllText(file, JsonSerializer.Serialize(new { version = "0.61.0", at = DateTimeOffset.UtcNow }));
        Assert.Contains("GEMINI_API_KEY", adapter.RecentRejection("0.61.0"));
        Assert.Equal("", adapter.RecentRejection("0.62.0")); // an upgrade gets a fresh chance

        File.WriteAllText(file, JsonSerializer.Serialize(new { version = "0.61.0", at = DateTimeOffset.UtcNow.AddDays(-15) }));
        Assert.Equal("", adapter.RecentRejection("0.61.0")); // a stale refusal does not stick

        File.WriteAllText(file, "not json");
        Assert.Equal("", adapter.RecentRejection("0.61.0")); // a damaged record never blocks the agent
        await Task.CompletedTask;
    }
}
