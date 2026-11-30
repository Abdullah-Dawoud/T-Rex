using Trex.Core.Agents;
using Trex.Core.Settings;

namespace Trex.Tests;

public sealed class OneClickSignInAndRolesTests
{
    [Fact]
    public void Sign_in_output_yields_the_https_page_and_detects_typed_input()
    {
        Assert.Equal("https://auth.openai.com/oauth/authorize?client_id=x&state=y",
            OneClickSignIn.FindPage("If your browser did not open, navigate to this URL: https://auth.openai.com/oauth/authorize?client_id=x&state=y.")?.AbsoluteUri);
        Assert.Null(OneClickSignIn.FindPage("Starting local login server on http://localhost:1455"));
        Assert.Null(OneClickSignIn.FindPage("visit https://user:pw@example.com/"));
        Assert.True(OneClickSignIn.NeedsTyping("Paste code here if prompted >"));
        Assert.False(OneClickSignIn.NeedsTyping("Opening browser to sign in..."));
        Assert.NotNull(OneClickSignIn.BackgroundArguments("codex"));
        Assert.NotNull(OneClickSignIn.BackgroundArguments("claude-code"));
        Assert.Null(OneClickSignIn.BackgroundArguments("opencode"));
    }

    [Fact]
    public void One_leader_one_backup_leader_and_an_ordered_list_of_backup_workers()
    {
        var settings = new TrexSettings();
        OrchestrationRoles.SetLeader(settings, "codex");
        OrchestrationRoles.SetLeader(settings, "claude-code");
        Assert.Equal("claude-code", settings.Leader);
        Assert.False(OrchestrationRoles.IsLeader(settings, "codex"));
        Assert.True(OrchestrationRoles.SetBackupLeader(settings, "opencode"));
        Assert.True(OrchestrationRoles.SetBackupLeader(settings, "codex"));
        Assert.Equal("codex", settings.BackupAgent);
        Assert.False(OrchestrationRoles.SetBackupLeader(settings, "claude-code"));
        Assert.True(OrchestrationRoles.ToggleBackupWorker(settings, "opencode"));
        Assert.True(OrchestrationRoles.ToggleBackupWorker(settings, "antigravity"));
        Assert.True(OrchestrationRoles.ToggleBackupWorker(settings, "gemini-cli"));
        Assert.Equal(["opencode", "antigravity", "gemini-cli"], OrchestrationRoles.WorkerList(settings));
        Assert.False(OrchestrationRoles.ToggleBackupWorker(settings, "claude-code"));
        OrchestrationRoles.MoveBackupWorker(settings, "gemini-cli", -2);
        Assert.Equal("gemini-cli", OrchestrationRoles.WorkerList(settings)[0]);
    }
}
