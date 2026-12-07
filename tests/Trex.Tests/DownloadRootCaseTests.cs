using Trex.Core.Downloads;

namespace Trex.Tests;

// Work order item 141: the approved-storage check ignored case on every operating system.
public sealed class DownloadRootCaseTests
{
    [Fact]
    public void A_sibling_that_differs_only_by_case_is_rejected_where_case_matters()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-root-case", "Downloads");
        var sibling = Path.Combine(Path.GetTempPath(), "trex-root-case", "downloads", "file.bin");

        Assert.False(DownloadManager.IsUnder(sibling, root, StringComparison.Ordinal));
        Assert.True(DownloadManager.IsUnder(Path.Combine(root, "file.bin"), root, StringComparison.Ordinal));
        Assert.True(DownloadManager.IsUnder(root, root, StringComparison.Ordinal));
    }

    [Fact]
    public void The_platform_rule_matches_the_file_system()
    {
        var root = Path.Combine(Path.GetTempPath(), "trex-root-case", "Downloads");
        var sibling = Path.Combine(Path.GetTempPath(), "trex-root-case", "downloads", "file.bin");
        Assert.Equal(OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal, DownloadManager.PathComparison);
        Assert.Equal(OperatingSystem.IsWindows(), DownloadManager.IsUnder(sibling, root, DownloadManager.PathComparison));
    }
}
