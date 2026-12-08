using Trex.Core.Platform;

namespace Trex.Tests;

/// <summary>
/// Storing a macOS keychain secret never builds a command string and never puts the value in the arguments: an argument is readable from the
/// process list by another account while security runs. The value is answered at security's own prompt, and a value that cannot be typed there is
/// refused rather than passed as an argument.
/// </summary>
public sealed class KeychainArgumentsTests
{
    [Theory]
    [InlineData("plain-value")]
    [InlineData("quote\"inside")]
    [InlineData("back\\slash")]
    [InlineData("  spaced  ")]
    [InlineData("semi;colon && rm -rf ~")]
    public void The_value_is_answered_at_the_prompt_and_never_on_the_command_line(string value)
    {
        var write = MacPlatformService.KeychainWrite("mcp-token", value);
        Assert.NotNull(write);
        var arguments = write!.Value.Arguments;
        Assert.Equal("add-generic-password", arguments[0]);
        Assert.Equal("-w", arguments[^1]);
        Assert.Contains(MacPlatformService.KeychainService, arguments);
        Assert.DoesNotContain("-i", arguments);
        Assert.DoesNotContain(arguments, argument => argument.Contains(value, StringComparison.Ordinal));
        // The prompt asks for the secret and its confirmation: one line each, so the value itself is never parsed as a command.
        Assert.Equal(value + "\n" + value + "\n", write.Value.Stdin);
    }

    [Theory]
    [InlineData("line\nbreak")]
    [InlineData("line\rbreak")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nabc\n-----END PRIVATE KEY-----")]
    public void A_value_that_cannot_be_typed_at_the_prompt_is_refused_and_never_becomes_an_argument(string value)
    {
        // security reads one line per prompt, so a line break would be read as the confirmation. Passing such a value as an argument would put
        // it in the process list, so it is refused instead: the caller reports that the secret was not saved.
        Assert.Null(MacPlatformService.KeychainWrite("mcp-token", value));
    }
}
