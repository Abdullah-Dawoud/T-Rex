using Trex.Desktop.Ui;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class WhisperAudioTests
{
    private static short[] Tone(double seconds, double amplitude, int rate = 16000, double hz = 220)
    {
        var samples = new short[(int)(seconds * rate)];
        for (var i = 0; i < samples.Length; i++) samples[i] = (short)(Math.Sin(2 * Math.PI * hz * i / rate) * amplitude * short.MaxValue);
        return samples;
    }

    [Fact]
    public void A_wav_file_round_trips_as_16kHz_16bit_mono()
    {
        var pcm = Tone(0.5, 0.4);
        var bytes = WavAudio.ToWav(pcm);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(16000, BitConverter.ToInt32(bytes, 24));   // sample rate
        Assert.Equal(1, BitConverter.ToInt16(bytes, 22));        // mono
        Assert.Equal(16, BitConverter.ToInt16(bytes, 34));       // 16 bit
        var back = WavAudio.ReadWav(bytes, out var rate, out var channels);
        Assert.Equal(16000, rate); Assert.Equal(1, channels);
        Assert.Equal(pcm, back);
    }

    [Fact]
    public void Stereo_48kHz_audio_becomes_mono_16kHz()
    {
        var mono = Tone(1.0, 0.5, 48000);
        var stereo = new short[mono.Length * 2];
        for (var i = 0; i < mono.Length; i++) { stereo[i * 2] = mono[i]; stereo[i * 2 + 1] = mono[i]; }
        var result = WavAudio.ToMono16k(stereo, 48000, 2);
        Assert.InRange(result.Length, 15990, 16010);
        Assert.InRange(result.Max(sample => (int)sample), 14000, 17000); // the level is kept
    }

    [Fact]
    public void Silence_is_cut_around_speech_and_pure_silence_gives_nothing()
    {
        var silence = new short[16000];
        var audio = silence.Concat(Tone(0.6, 0.3)).Concat(silence).Concat(silence).ToArray(); // 1 s quiet, 0.6 s speech, 2 s quiet
        var trimmed = WavAudio.TrimSilence(audio);
        Assert.InRange(trimmed.Length, (int)(0.6 * 16000), (int)(1.1 * 16000)); // speech plus a short pad each side
        Assert.Empty(WavAudio.TrimSilence(new short[32000]));
        Assert.Empty(WavAudio.TrimSilence(Tone(2.0, 0.002)));                      // room noise is not speech
        Assert.Empty(WavAudio.TrimSilence(Tone(0.1, 0.3)));                        // a click is too short
    }

    [Fact]
    public void A_quiet_microphone_is_brought_up_but_never_more_than_eight_times()
    {
        var quiet = Tone(0.5, 0.05);                      // peak about 1640: raised, but capped at 8x (about 13100)
        var loud = WavAudio.Normalize(quiet);
        Assert.InRange(loud.Max(sample => (int)sample), 12500, 13500);
        var medium = WavAudio.Normalize(Tone(0.5, 0.2));  // peak about 6550: 4.5x brings it to 90 % of full scale
        Assert.InRange(medium.Max(sample => (int)sample), 28000, 30500);
        var veryQuiet = Tone(0.5, 0.01);
        Assert.True(WavAudio.Normalize(veryQuiet).Max(sample => (int)sample) <= veryQuiet.Max(sample => (int)sample) * 8 + 1);
    }

    [Fact]
    public void The_language_toggle_cycles_Auto_English_Arabic()
    {
        Assert.Equal("en", DictationOptions.Next("auto"));
        Assert.Equal("ar", DictationOptions.Next("en"));
        Assert.Equal("auto", DictationOptions.Next("ar"));
        Assert.Equal("Arabic", DictationOptions.LabelOf("ar"));
    }
}
