using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

public class BatchUiTests
{
    [Fact]
    public void The_chat_row_acts_on_every_turn_of_its_conversation()
    {
        var t1 = new SessionSummary { Id = "t1", Title = "One" };
        var t2 = new SessionSummary { Id = "t2", Title = "Two", ContinuedFrom = "t1" };
        var t3 = new SessionSummary { Id = "t3", Title = "Three", ContinuedFrom = "t2" };
        var other = new SessionSummary { Id = "x", Title = "Other" };
        var chain = ConversationList.ChainOf(t3, [t1, t2, t3, other]);
        Assert.Equal(["t3", "t2", "t1"], chain.Select(turn => turn.Id));
        Assert.Equal(["x"], ConversationList.ChainOf(other, [t1, t2, t3, other]).Select(turn => turn.Id));
    }

    [Fact]
    public void Dictation_reads_the_first_microphone_from_the_ffmpeg_device_list()
    {
        const string listing = "[dshow @ 000] DirectShow video devices (some may be both video and audio devices)\n"
            + "[dshow @ 000]  \"Integrated Camera\" (video)\n[dshow @ 000] DirectShow audio devices\n"
            + "[dshow @ 000]  \"Microphone (NVIDIA Broadcast)\" (audio)\n[dshow @ 000]  \"Stereo Mix (Realtek(R) Audio)\" (audio)\n";
        Assert.Equal("Microphone (NVIDIA Broadcast)", FfmpegWhisperDictation.ParseDirectShowMicrophone(listing));
        Assert.Null(FfmpegWhisperDictation.ParseDirectShowMicrophone("no devices"));
    }

    [Fact]
    public void Windows_speech_can_load_because_built_in_COM_is_enabled_in_the_project()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Trex.slnx"))) repository = repository.Parent;
        Assert.NotNull(repository);
        var project = File.ReadAllText(Path.Combine(repository.FullName, "src", "Trex.Desktop", "Trex.Desktop.csproj"));
        Assert.Contains("<BuiltInComInteropSupport>true</BuiltInComInteropSupport>", project);
        Assert.DoesNotContain("<BuiltInComInteropSupport>false</BuiltInComInteropSupport>", project);
    }

    [Fact]
    public void The_model_picker_always_offers_the_five_effort_levels()
    {
        Assert.Equal(["", "low", "medium", "high", "max"], ModelPicker.GenericEfforts.Select(item => item.Value));
        Assert.Equal(["Auto", "Low", "Medium", "High", "Max"], ModelPicker.GenericEfforts.Select(item => item.Label));
    }
}
