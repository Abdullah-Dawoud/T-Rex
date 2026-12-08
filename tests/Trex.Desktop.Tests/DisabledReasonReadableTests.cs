using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>The reason a control is disabled is set in the readable secondary text colour and body-small size, not the faintest caption style.</summary>
public sealed class DisabledReasonReadableTests
{
    [Fact]
    public void The_reasons_beside_disabled_controls_use_the_secondary_text_colour()
    {
        var pages = Path.Combine(Root(), "src", "Trex.Desktop", "Pages");
        Assert.Contains("Kit.Text(\"Open a project first.\", \"small\", \"Text2Brush\")", File.ReadAllText(Path.Combine(pages, "OnboardingView.cs")));
        Assert.Contains("var profileReason = Kit.Text(\"\", \"small\", \"Text2Brush\");", File.ReadAllText(Path.Combine(pages, "PermissionsView.cs")));
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        return directory!.FullName;
    }
}
