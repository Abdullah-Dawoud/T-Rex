using Trex.Core.Runtime;

namespace Trex.Tests;

/// <summary>
/// Work order item 137: the process pump read a whole line before any limit applied, so a child could use unbounded memory with one
/// newline-free line. Lines are now read in bounded chunks and an over-long line is handed on capped, with a truncation marker.
/// </summary>
public sealed class ProcessLineLimitTests
{
    private static async Task<List<string>> LinesAsync(string text, int limit)
    {
        var lines = new List<string>();
        await ProcessRunner.ReadLinesAsync(new StringReader(text), limit, lines.Add, default);
        return lines;
    }

    [Fact]
    public async Task A_very_long_line_is_capped_with_a_truncation_marker()
    {
        var lines = await LinesAsync(new string('x', 10000) + "\nnext", 100);
        Assert.Equal(2, lines.Count);
        Assert.StartsWith(new string('x', 100) + " [line truncated by T-Rex: 9900 more characters", lines[0], StringComparison.Ordinal);
        Assert.Equal("next", lines[1]);
    }

    [Fact]
    public async Task Line_ends_match_ReadLine()
    {
        Assert.Equal(["a", "b", "c", "", "d"], await LinesAsync("a\r\nb\rc\n\nd", 100));
        Assert.Empty(await LinesAsync("", 100));
        Assert.Equal(["only"], await LinesAsync("only\n", 100));
    }
}
