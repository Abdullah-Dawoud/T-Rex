using Trex.Desktop.Pages;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 19: the Settings column carried sixteen sections, and three of them only left Settings for a page that is
/// already in the sidebar. The app's permissions screen answered to three names.
/// </summary>
public sealed class SettingsSectionsAndPermissionsNameTests
{
    [Fact]
    public void Settings_lists_settings_and_not_links_to_other_pages()
    {
        var ids = SettingsPage.Sections.Select(section => section.Id).ToArray();
        Assert.DoesNotContain("memory", ids);
        Assert.DoesNotContain("teams", ids);
        // "tools" held one line of text and a button to the Tools page, so it was not a setting either: the sidebar entry is the
        // way in now.
        Assert.DoesNotContain("tools", ids);
        Assert.Contains("safety", ids);
    }

    [Fact]
    public void The_permissions_screen_has_one_name()
    {
        Assert.Contains("Kit.SectionHeader(\"Permissions\"", Read("Pages", "SettingsPage.cs"));
        Assert.Contains("ShowAsync(\"Permissions\"", Read("Pages", "PermissionsView.cs"));
        Assert.Contains("Item(\"Permissions...\"", Read("Pages", "HomePage.cs"));
        Assert.DoesNotContain("Approvals and permissions", Read("Pages", "SettingsPage.cs"));
        Assert.DoesNotContain("Approvals and permissions", Read("Pages", "PermissionsView.cs"));
        Assert.DoesNotContain("What agents may do...", Read("Pages", "HomePage.cs"));
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
