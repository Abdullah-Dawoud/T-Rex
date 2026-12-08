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
    public void The_language_toggle_cycles_Arabic_and_English()
    {
        Assert.Equal("en", DictationOptions.Next("ar"));
        Assert.Equal("ar", DictationOptions.Next("en"));
        Assert.Equal("Arabic", DictationOptions.LabelOf("ar"));
        Assert.Equal("Arabic", DictationOptions.LabelOf("auto")); // an old saved setting lands on the default, not on a third option
    }

    [Fact]
    public void The_gate_finds_two_phrases_apart_and_pads_them()
    {
        var speech = Tone(0.6, 0.3);
        var audio = new short[16000].Concat(speech).Concat(new short[24000]).Concat(speech).Concat(new short[16000]).ToArray();
        var segments = SpeechGate.Segments(audio);
        Assert.Equal(2, segments.Count);
        Assert.InRange(segments[0].Start, 13400, 14000); // 1 s in, less the 150 ms pad
        Assert.InRange(segments[0].End, 27000, 29000);   // 1.6 s in, plus the pad
        Assert.True(segments[1].Start > segments[0].End);
    }

    [Fact]
    public void The_gate_hears_a_quiet_voice_and_rejects_silence_and_a_click()
    {
        Assert.NotEmpty(SpeechGate.Segments(Tone(1.0, 0.012))); // a quiet microphone still counts as speech
        Assert.Empty(SpeechGate.Segments(new short[32000]));    // nothing was said
        Assert.Empty(SpeechGate.Segments(Tone(0.1, 0.3)));      // a click is too short
        Assert.Empty(SpeechGate.Segments(Tone(2.0, 0.002)));    // room noise is not speech
    }
}
