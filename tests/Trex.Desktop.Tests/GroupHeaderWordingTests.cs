using Xunit;

namespace Trex.Desktop.Tests;

/// <summary>
/// Finding 224: the tool group header read "backend-dev · 12 calls · 3.4s" - a term and a precision nobody needs.
/// </summary>
public sealed class GroupHeaderWordingTests
{
    [Fact]
    public void The_group_header_counts_steps_and_whole_seconds()
    {
        var blocks = Read("Pages", "RuntimeDetailsView.Blocks.cs");
        Assert.Contains("calls.Length + \" steps\"", blocks);
        Assert.Contains("seconds.ToString(\"0\") + \"s\"", blocks);
        Assert.DoesNotContain("seconds.ToString(\"0.0\")", blocks);
    }

    private static string Read(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Trex.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(new[] { directory.FullName, "src", "Trex.Desktop" }.Concat(parts).ToArray()));
    }
}
