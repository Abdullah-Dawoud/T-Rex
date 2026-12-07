using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// Work order item 136: local MCP response lines were read without a size cap and remote responses were fully buffered, so one
/// oversized response could exhaust memory. Every read is now bounded and fails with a clear error above the cap.
/// </summary>
public sealed class McpResponseLimitTests
{
    [Fact]
    public async Task A_local_line_above_the_cap_fails_with_a_bounded_error()
    {
        using var reader = new StringReader(new string('x', 5000) + "\n{\"id\":1}\n");
        var error = await Assert.ThrowsAsync<McpResponseTooLargeException>(() => McpProbe.ReadBoundedLineAsync(reader, 1000, default));
        Assert.Contains("larger than", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Local_lines_within_the_cap_read_as_before()
    {
        using var reader = new StringReader("first\r\nsecond\nlast");
        Assert.Equal("first", await McpProbe.ReadBoundedLineAsync(reader, 1000, default));
        Assert.Equal("second", await McpProbe.ReadBoundedLineAsync(reader, 1000, default));
        Assert.Equal("last", await McpProbe.ReadBoundedLineAsync(reader, 1000, default));
        Assert.Null(await McpProbe.ReadBoundedLineAsync(reader, 1000, default));
    }

    [Fact]
    public async Task A_remote_body_above_the_cap_fails_whether_or_not_it_declares_its_length()
    {
        using var declared = new StringContent(new string('x', 5000));
        await Assert.ThrowsAsync<McpResponseTooLargeException>(() => McpProbe.ReadBoundedBodyAsync(declared, 1000, default));
        using var undeclared = new StreamContent(new MemoryStream(new byte[5000]));
        undeclared.Headers.ContentLength = null;
        await Assert.ThrowsAsync<McpResponseTooLargeException>(() => McpProbe.ReadBoundedBodyAsync(undeclared, 1000, default));
    }

    [Fact]
    public async Task A_remote_body_within_the_cap_reads_as_text()
    {
        using var content = new StringContent("data: {\"id\":1}\n");
        Assert.Equal("data: {\"id\":1}\n", await McpProbe.ReadBoundedBodyAsync(content, 1000, default));
    }

    [Fact]
    public void The_error_is_an_io_failure_the_gateway_already_reports()
    {
        Assert.IsAssignableFrom<IOException>(new McpResponseTooLargeException(1024 * 1024));
    }
}
