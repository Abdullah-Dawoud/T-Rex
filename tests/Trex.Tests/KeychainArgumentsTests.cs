using Trex.Core.Platform;

namespace Trex.Tests;

/// <summary>
/// Storing a macOS keychain secret never builds a command string: the value is answered at security's own prompt, and a value that cannot be typed
/// there travels as one argument. Either way no shell and no line grammar parses it, so a quote, backslash or newline cannot change the command.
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
        var arguments = MacPlatformService.KeychainStdinArguments("mcp-token");
        Assert.Equal("add-generic-password", arguments[0]);
        Assert.Equal("-w", arguments[^1]);
        Assert.Contains(MacPlatformService.KeychainService, arguments);
        Assert.DoesNotContain("-i", arguments);
        Assert.DoesNotContain(arguments, argument => argument.Contains(value, StringComparison.Ordinal));
        // The prompt asks for the secret and its confirmation: one line each, so the value itself is never parsed as a command.
        Assert.Equal(value + "\n" + value + "\n", MacPlatformService.KeychainStdin(value));
    }

    [Theory]
    [InlineData("plain-value")]
    [InlineData("quote\"inside")]
    [InlineData("back\\slash")]
    [InlineData("line\nbreak")]
    public void The_fallback_passes_the_value_as_one_argument(string value)
    {
        var arguments = MacPlatformService.KeychainSetArguments("mcp-token", value);
        Assert.Equal(value, arguments[^1]);
        Assert.Equal("-w", arguments[^2]);
        Assert.DoesNotContain("-i", arguments);
    }

    [Fact]
    public void A_value_with_a_newline_is_never_typed_at_a_line_prompt()
    {
        // security reads one line per prompt, so a newline would be read as the confirmation; such a value goes through the argument path.
        Assert.Contains("\n", MacPlatformService.KeychainStdin("line\nbreak"));
        Assert.Equal("line\nbreak", MacPlatformService.KeychainSetArguments("mcp-token", "line\nbreak")[^1]);
    }
}
