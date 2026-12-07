using Trex.Core.Orchestration;

namespace Trex.Tests;

/// <summary>
/// Work order item 64: a large outside folder was walked to the end after the file limit, and the caller was not told the copy was
/// incomplete. The copy now stops at the limit and reports that it was truncated.
/// </summary>
public sealed class OutsideReadLimitTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trex-outside-limit-").FullName;

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void A_folder_over_the_file_limit_stops_at_the_limit_and_reports_truncation()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "many")).FullName;
        for (var index = 0; index < OutsideReadPolicy.MaxFiles + 25; index++) File.WriteAllText(Path.Combine(folder, $"file-{index:D4}.txt"), "x");
        long total = 0;
        var copies = OutsideReadPolicy.CopyReadOnly(folder, Path.Combine(_root, "staging"), Path.Combine(_root, "data"), ref total, out var truncated);
        Assert.Equal(OutsideReadPolicy.MaxFiles, copies.Count);
        Assert.True(truncated);
    }

    [Fact]
    public void A_small_folder_is_copied_whole_and_not_reported_as_truncated()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "few")).FullName;
        for (var index = 0; index < 3; index++) File.WriteAllText(Path.Combine(folder, $"file-{index}.txt"), "x");
        long total = 0;
        var copies = OutsideReadPolicy.CopyReadOnly(folder, Path.Combine(_root, "staging"), Path.Combine(_root, "data"), ref total, out var truncated);
        Assert.Equal(3, copies.Count);
        Assert.False(truncated);
    }

    [Fact]
    public void A_used_up_size_budget_stops_the_copy_and_reports_truncation()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "budget")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.txt"), "x");
        long total = OutsideReadPolicy.MaxTotalBytes;
        var copies = OutsideReadPolicy.CopyReadOnly(folder, Path.Combine(_root, "staging"), Path.Combine(_root, "data"), ref total, out var truncated);
        Assert.Empty(copies);
        Assert.True(truncated);
    }
}
