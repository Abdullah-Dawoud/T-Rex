using Xunit;
using Trex.Desktop.Ui;

namespace Trex.Desktop.Tests;

// Work order item 145: a failed device-list read threw AggregateException past the handler instead of "no microphone found".
public sealed class MicrophoneListingTests
{
    [Fact]
    public void A_failed_device_read_means_no_microphone_instead_of_an_exception()
    {
        var failed = Task.FromException<string>(new IOException("The pipe has been ended."));

        var listing = FfmpegWhisperDictation.DeviceListing(failed);

        Assert.Equal("", listing);
        Assert.Null(FfmpegWhisperDictation.ParseDirectShowMicrophone(listing));
    }

    [Fact]
    public void A_finished_read_is_used()
    {
        var listing = FfmpegWhisperDictation.DeviceListing(Task.FromResult("[dshow] \"Microphone Array\" (audio)\n"));
        Assert.Equal("Microphone Array", FfmpegWhisperDictation.ParseDirectShowMicrophone(listing));
    }
}
