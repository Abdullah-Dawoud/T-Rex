using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Trex.Core.Sessions;

namespace Trex.Desktop.Ui;

internal static class CompletionChime
{
    private const int SampleRate = 24_000;
    private const uint MemorySystemSound = 0x0020_0006;
    private static readonly object Playback = new();

    // A continuation can retain an older outcome until the current run actually finishes.
    internal static bool? NeedsAttention(Session session, Outcome? previousOutcome)
    {
        if (session.CompletedAt is null || session.Outcome is null || ReferenceEquals(session.Outcome, previousOutcome)) return null;
        return session.Status switch
        {
            SessionStatus.Complete or SessionStatus.CompleteWithFallback => false,
            SessionStatus.Partial or SessionStatus.Failed or SessionStatus.StartFailed or SessionStatus.Unverified
                or SessionStatus.OutputReadyReviewIncomplete => true,
            _ => null,
        };
    }

    private static string? UnixPlayer
    {
        get
        {
            if (OperatingSystem.IsMacOS() && File.Exists("/usr/bin/afplay")) return "/usr/bin/afplay";
            if (OperatingSystem.IsLinux() && File.Exists("/usr/bin/paplay")) return "/usr/bin/paplay";
            if (OperatingSystem.IsLinux() && File.Exists("/usr/bin/aplay")) return "/usr/bin/aplay";
            return null;
        }
    }

    internal static bool IsAvailable => OperatingSystem.IsWindows() || UnixPlayer is not null;

    internal static Task<bool> PlayAsync(string tone, int volume, bool needsAttention = false) => Task.Run(() =>
    {
        if (volume <= 0) return true;
        lock (Playback)
        {
            try
            {
                var audio = Wave(tone, volume, needsAttention);
                if (OperatingSystem.IsWindows())
                {
                    var buffer = GCHandle.Alloc(audio, GCHandleType.Pinned);
                    try { return PlaySound(buffer.AddrOfPinnedObject(), IntPtr.Zero, MemorySystemSound); }
                    finally { buffer.Free(); }
                }
                if (UnixPlayer is not { } player) return false;

                var file = Path.GetTempFileName();
                try
                {
                    File.WriteAllBytes(file, audio);
                    var start = new ProcessStartInfo(player) { UseShellExecute = false, CreateNoWindow = true };
                    if (player.EndsWith("/aplay", StringComparison.Ordinal)) start.ArgumentList.Add("-q");
                    start.ArgumentList.Add(file);
                    using var process = Process.Start(start);
                    if (process is null) return false;
                    if (process.WaitForExit(3000)) return process.ExitCode == 0;
                    process.Kill();
                    return false;
                }
                finally { File.Delete(file); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException
                or DllNotFoundException or EntryPointNotFoundException) { return false; }
        }
    });

    // Two fixed chimes shipped with the app, synthesized directly to 16-bit PCM WAV.
    internal static byte[] Wave(string tone, int volume, bool needsAttention)
    {
        var bell = tone == "bell";
        var first = needsAttention ? (bell ? 523.25 : 440.0) : (bell ? 659.25 : 523.25);
        var second = needsAttention ? first / 1.25 : first * 1.5;
        var onset = bell ? 0.16 : 0.11;
        var duration = bell ? 0.54 : 0.42;
        var samples = (int)(duration * SampleRate);
        var gain = Math.Clamp(volume, 0, 100) * (0.24 / 100);
        using var stream = new MemoryStream(44 + 2 * samples);
        using var wave = new BinaryWriter(stream);
        wave.Write("RIFF"u8); wave.Write(36 + 2 * samples); wave.Write("WAVEfmt "u8);
        wave.Write(16); wave.Write((short)1); wave.Write((short)1); wave.Write(SampleRate);
        wave.Write(SampleRate * 2); wave.Write((short)2); wave.Write((short)16);
        wave.Write("data"u8); wave.Write(2 * samples);
        for (var i = 0; i < samples; i++)
        {
            var time = i / (double)SampleRate;
            var tail = Math.Min(1, (duration - time) / 0.06);
            var sample = Note(first, time) + 0.8 * Note(second, time - onset);
            wave.Write((short)(sample * tail * gain * short.MaxValue));
        }
        return stream.ToArray();

        double Note(double frequency, double time)
        {
            if (time < 0) return 0;
            var phase = Math.Tau * frequency * time;
            var envelope = Math.Min(1, time / 0.016) * Math.Exp(-time * (bell ? 11 : 15));
            return (Math.Sin(phase) + (bell ? 0.15 * Math.Sin(phase * 2) : 0)) * envelope;
        }
    }

    // SND_SYSTEM | SND_MEMORY | SND_NODEFAULT, synchronously on the worker thread.
    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);
}
