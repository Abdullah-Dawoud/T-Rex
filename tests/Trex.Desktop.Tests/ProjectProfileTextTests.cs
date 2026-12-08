using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 10: the permissions dialog opened with "Project execution profile", two greyed buttons and a status
/// line that contradicted them. It now says the current state in one sentence and explains a greyed button.
/// </summary>
public sealed class ProjectProfileTextTests
{
    [Fact]
    public void The_state_is_one_plain_sentence()
    {
        Assert.Equal("Open a project to choose how the AI works in it.", PermissionsView.ProfileState(false, false, false, false, true));
        Assert.Equal("The AI can change files in this project without asking each time.", PermissionsView.ProfileState(true, false, true, true, true));
        Assert.Equal("The AI can change files in this project, and asks before anything risky.", PermissionsView.ProfileState(true, false, false, true, true));
        Assert.Equal("This project is read-only: the AI cannot change its files.", PermissionsView.ProfileState(true, false, false, false, true));
    }

    [Fact]
    public void A_greyed_button_says_why()
    {
        Assert.Equal("Open a project first.", PermissionsView.ProfileReason(false, false, true));
        Assert.Equal("Restart without Safe Mode to change this.", PermissionsView.ProfileReason(true, true, true));
        Assert.Equal("Turn on \"Write project files\" below first.", PermissionsView.ProfileReason(true, false, false));
        Assert.Equal("", PermissionsView.ProfileReason(true, false, true));
    }
}
