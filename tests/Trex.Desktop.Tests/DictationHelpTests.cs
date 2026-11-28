using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

public class DictationHelpTests
{
    [Fact]
    public void Every_startup_failure_becomes_a_readable_message_and_never_an_exception()
    {
        foreach (var ex in new Exception[]
        {
            new InvalidOperationException("No Windows speech recognizer is installed. Add a speech language."),
            new InvalidOperationException("Cannot find the audio device."),
            new System.Runtime.InteropServices.COMException("Class not registered"),
            new FileNotFoundException("System.Speech"),
            new UnauthorizedAccessException(),
            new NotSupportedException("odd"),
        })
        {
            var text = DictationHelp.Explain(ex);
            Assert.False(string.IsNullOrWhiteSpace(text));
        }
    }

    [Fact]
    public void A_missing_microphone_message_says_where_to_fix_it()
    {
        var text = DictationHelp.Explain(new InvalidOperationException("Cannot find the audio device."));
        Assert.Contains("Settings", text);
        Assert.Contains("Sound", text);
    }

    [Fact]
    public void Factory_returns_a_dictation_or_a_reason_never_throws()
    {
        var (dictation, problem) = DictationFactory.Create(System.Globalization.CultureInfo.GetCultureInfo("ar-SA"));
        using (dictation) Assert.True(dictation is not null || problem.Length > 0);
    }
}
