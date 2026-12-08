using Trex.Core.Orchestration;
using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>The one exception to the always-confirmed promise is its own line, not the last sentence of a long paragraph.</summary>
public sealed class FullAccessExceptionFirstTests
{
    [Fact]
    public void The_exception_is_its_own_string_and_the_full_text_is_unchanged()
    {
        Assert.Equal(ApprovalPromises.Headline + " " + ApprovalPromises.Detail + " " + ApprovalPromises.Exception, ApprovalPromises.Full);
        Assert.Contains("does not intercept that shell", ApprovalPromises.Exception);
        Assert.DoesNotContain("intercept", ApprovalPromises.Headline + ApprovalPromises.Detail);
        Assert.True(ApprovalPromises.Exception.Split(' ').Length < 25);
    }

    [Fact]
    public void The_permissions_page_shows_the_exception_directly_under_the_promise()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        var view = File.ReadAllText(Path.Combine(directory!.FullName, "src", "Trex.Desktop", "Pages", "PermissionsView.cs"));
        var headline = view.IndexOf("ApprovalPromises.Headline", StringComparison.Ordinal);
        var exception = view.IndexOf("), exception,", StringComparison.Ordinal);
        var detail = view.IndexOf("ApprovalPromises.Detail", StringComparison.Ordinal);
        Assert.True(headline > 0 && headline < exception && exception < detail);
    }
}
