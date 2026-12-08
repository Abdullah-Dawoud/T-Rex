using Trex.Core.Platform;

namespace Trex.Tests;

/// <summary>
/// The macOS keychain command carries the secret as its own argument, so no shell and no line grammar ever parses a value: a quote, a backslash or
/// a newline cannot change the command that runs.
/// </summary>
public sealed class KeychainArgumentsTests
{
    [Theory]
    [InlineData("plain-value")]
    [InlineData("quote\"inside")]
    [InlineData("back\\slash")]
    [InlineData("line\nbreak")]
    [InlineData("  spaced  ")]
    [InlineData("semi;colon && rm -rf ~")]
    public void The_value_travels_as_one_argument_with_no_command_grammar(string value)
    {
        var arguments = MacPlatformService.KeychainSetArguments("mcp-token", value);
        Assert.Equal(value, arguments[^1]);
        Assert.Equal("add-generic-password", arguments[0]);
        Assert.Contains(MacPlatformService.KeychainService, arguments);
        // No command is written to stdin, so nothing splits or quotes the value.
        Assert.DoesNotContain("-i", arguments);
    }
}
