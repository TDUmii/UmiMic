using System.Runtime.InteropServices;
using NAudio.Wave;

namespace UmiMic.Check;

/// <summary>Drive the same session callback as WASAPI without opening any microphone.</summary>
internal sealed class GeneratedCapture : IWaveIn
{
    private readonly object _sync = new();
    private readonly byte[] _bytes = new byte[480 * sizeof(float)];
    private int _sample;
    private Timer? _timer;
    public WaveFormat WaveFormat { get; set; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);
    public event EventHandler<WaveInEventArgs>? DataAvailable;
    public event EventHandler<StoppedEventArgs>? RecordingStopped;

    public void StartRecording()
    {
        lock (_sync) _timer = new Timer(EmitBlock, null, 0, 10);
    }

    private void EmitBlock(object? state)
    {
        lock (_sync)
        {
            if (_timer == null) return;
            var pcm = MemoryMarshal.Cast<byte, float>(_bytes);
            for (int i = 0; i < pcm.Length; i++)
                pcm[i] = (float)(.014 * Math.Sin(_sample++ * Math.Tau * 184 / 48000));
            DataAvailable?.Invoke(this, new WaveInEventArgs(_bytes, _bytes.Length));
        }
    }

    public void StopRecording()
    {
        lock (_sync) { _timer?.Dispose(); _timer = null; }
        RecordingStopped?.Invoke(this, new StoppedEventArgs());
    }

    public void Dispose() => StopRecording();
}
