using Trex.Core.Spino;

namespace Trex.Desktop.Spino;

/// <summary>
/// The microphone, as 32 ms frames of 16 kHz mono audio (the size the voice detector reads). Windows only (NAudio's waveIn); on other
/// systems <see cref="Start"/> throws and Spino listens through the browser instead.
/// </summary>
public sealed class SpinoMic : IDisposable
{
    private NAudio.Wave.WaveInEvent? _wave;
    private readonly List<short> _pending = [];

    /// <summary>One frame of <see cref="SileroVad.FrameSamples"/> samples. Background thread.</summary>
    public event Action<short[]>? Frame;
    /// <summary>The microphone stopped by itself (unplugged, taken by another app). Background thread.</summary>
    public event Action<string>? Stopped;

    public bool Running => _wave is not null;

    /// <summary>The microphones Windows lists, by the names Spino's settings show.</summary>
    public static IReadOnlyList<string> Devices()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var names = new List<string>();
        try
        {
            for (var i = 0; i < NAudio.Wave.WaveInEvent.DeviceCount; i++) names.Add(NAudio.Wave.WaveInEvent.GetCapabilities(i).ProductName);
        }
        catch (Exception ex) when (ex is NAudio.MmException or DllNotFoundException or EntryPointNotFoundException) { }
        return names;
    }

    public void Start(string device = "")
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Spino's own microphone works on Windows.");
        if (_wave is not null) return;
        var index = -1;
        if (device.Length > 0)
        {
            var devices = Devices();
            for (var i = 0; i < devices.Count; i++)
                if (string.Equals(devices[i], device, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
        }
        var wave = new NAudio.Wave.WaveInEvent
        {
            DeviceNumber = index, WaveFormat = new NAudio.Wave.WaveFormat(SileroVad.SampleRate, 16, 1), BufferMilliseconds = 32, NumberOfBuffers = 4,
        };
        wave.DataAvailable += (_, e) => Deliver(e.Buffer, e.BytesRecorded);
        wave.RecordingStopped += (_, e) =>
        {
            if (_wave == wave && e.Exception is { } problem) Stopped?.Invoke(problem.Message);
        };
        try { wave.StartRecording(); }
        catch (NAudio.MmException ex)
        {
            wave.Dispose();
            throw new InvalidOperationException("Spino found no microphone it can use: " + ex.Message, ex);
        }
        _wave = wave;
    }

    private void Deliver(byte[] buffer, int bytes)
    {
        lock (_pending)
        {
            for (var i = 0; i + 1 < bytes; i += 2) _pending.Add((short)(buffer[i] | buffer[i + 1] << 8));
            while (_pending.Count >= SileroVad.FrameSamples)
            {
                var frame = _pending.GetRange(0, SileroVad.FrameSamples).ToArray();
                _pending.RemoveRange(0, SileroVad.FrameSamples);
                Frame?.Invoke(frame);
            }
        }
    }

    public void Stop()
    {
        var wave = _wave;
        _wave = null;
        if (wave is null) return;
        try { wave.StopRecording(); } catch (NAudio.MmException) { }
        wave.Dispose();
        lock (_pending) _pending.Clear();
    }

    public void Dispose() => Stop();
}
