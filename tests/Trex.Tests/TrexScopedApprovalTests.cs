using System.Text.Json;
using Trex.Core;
using Trex.Core.Orchestration;
using Trex.Core.Settings;
using Xunit;

namespace Trex.Tests;

public sealed class TrexScopedApprovalTests
{
    private static readonly string Project = Path.GetFullPath("approval-project");
    private static ApprovalRequest Request => new("Allow commands?", "Run checks", ["Engineer"]) { Capability = "commands", Provider = "codex:profile-one", TaskId = "t1" };
    private static ScopedApproval Grant(ApprovalScope scope) => new() { Project = Project, Capability = "commands", Provider = Request.Provider, SessionId = "s1", TaskId = "t1", Scope = scope };
    [Theory]
    [InlineData(ApprovalScope.Task)] [InlineData(ApprovalScope.Session)] [InlineData(ApprovalScope.Project)] [InlineData(ApprovalScope.ProviderInProject)] [InlineData(ApprovalScope.AskEveryTime)]
    public void Exact_project_capability_and_classification_are_required(ApprovalScope scope)
    {
        var grant = Grant(scope);
        Assert.True(grant.Matches(Request, Project, "s1"));
        Assert.False(grant.Matches(Request, Project + "-other", "s1"));
        Assert.False(grant.Matches(Request with { Capability = "write-project" }, Project, "s1"));
        Assert.False(grant.Matches(new("Sensitive action", "Payment", []), Project, "s1"));
        Assert.False(grant.Matches(Request, "", "s1"));
    }
    [Fact]
    public void Unbounded_provider_cost_cannot_reuse_persistent_project_consent()
    {
        var request = Request with { SessionOnly = true };
        Assert.False(Grant(ApprovalScope.Project).Matches(request, Project, "s1"));
        Assert.False(Grant(ApprovalScope.ProviderInProject).Matches(request, Project, "s1"));
        Assert.True(Grant(ApprovalScope.Session).Matches(request, Project, "s1"));
        Assert.False(Grant(ApprovalScope.Session).Matches(request, Project, "s2"));
    }

    [Fact]
    public void Task_session_and_provider_do_not_cross_their_boundaries()
    {
        Assert.False(Grant(ApprovalScope.Task).Matches(Request with { TaskId = "t2" }, Project, "s1"));
        Assert.False(Grant(ApprovalScope.Task).Matches(Request, Project, "s2"));
        Assert.False(Grant(ApprovalScope.Session).Matches(Request, Project, "s2"));
        Assert.True(Grant(ApprovalScope.Session).Matches(Request with { TaskId = "t2" }, Project, "s1"));
        Assert.False(Grant(ApprovalScope.ProviderInProject).Matches(Request with { Provider = "codex:profile-two" }, Project, "s1"));
        Assert.True(Grant(ApprovalScope.Project).Matches(Request with { Provider = "other" }, Project, "s2"));
        Assert.False(Grant(ApprovalScope.Once).Matches(Request, Project, "s1"));
        Assert.False(Grant(ApprovalScope.Deny).Matches(Request, Project, "s1"));
    }
    [Fact]
    public void Malformed_saved_grants_are_dropped_and_optional_labels_are_normalized()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-grant-normalization-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(Trex.Core.Platform.PlatformFactory.Create(root));
        var settings = new TrexSettings();
        settings.Approvals.Saved.Add(null!);
        settings.Approvals.Saved.Add(Grant(ApprovalScope.Project) with { Capability = null! });
        settings.Approvals.Saved.Add(Grant(ApprovalScope.Session));
        settings.Approvals.Saved.Add(Grant(ApprovalScope.Project) with { Label = null!, ProviderLabel = null!, SessionId = null!, TaskId = null! });
        core.SaveSettings(settings);
        var retained = Assert.Single(core.SettingsStore.Load().Approvals.Saved);
        Assert.Equal("", retained.Label); Assert.Equal("", retained.ProviderLabel);
        Assert.True(retained.Matches(Request, Project, "new-session"));
    }

    [Fact]
    public void Saved_project_choice_round_trips_without_altering_permission_switches()
    {
        var settings = new TrexSettings(); settings.Permissions.RunCommands = false;
        settings.Approvals.Saved.Add(Grant(ApprovalScope.ProviderInProject));
        var restored = JsonSerializer.Deserialize<TrexSettings>(JsonSerializer.Serialize(settings, Json.Options), Json.Options)!;
        Assert.False(restored.Permissions.RunCommands);
        Assert.True(Assert.Single(restored.Approvals.Saved).Matches(Request, Project, "s2"));
        Assert.True(ApprovalRules.MustAsk(ApprovalMode.TrustSession, ActionKind.Destructive, true, true));
        Assert.True(ApprovalRules.MustAsk(ApprovalMode.TrustSession, ActionKind.ExternalCommunication, true, true));
    }
}
