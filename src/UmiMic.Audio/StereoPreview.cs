using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace UmiMic.Audio;

/// <summary>Two short, quiet notes, routed through the same virtual speaker and live effects as other apps.</summary>
internal sealed class StereoPreview : IWaveProvider, IDisposable
{
    private const int Rate = 48000, Half = 33600, Total = Half * 2;
    private int _position;
    private MMDevice? _bridge;
    private WasapiOut? _player;
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

    internal void Play(string id)
    {
        using var devices = new MMDeviceEnumerator();
        _bridge = devices.GetDevice(id);
        if (!SpeakerDevices.IsBridge(_bridge) || _bridge.State != DeviceState.Active)
            throw new InvalidOperationException("Không thấy loa ảo để thử âm.");
        _player = new WasapiOut(_bridge, AudioClientShareMode.Shared, true, 20);
        _player.Init(this);
        _player.Play();
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        int n = Math.Min(Total - _position, count / 8);
        var samples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, n * 8));
        samples.Clear();
        for (int i = 0; i < n; i++, _position++)
        {
            int side = _position / Half;
            double t = (_position % Half) / (double)Rate - .09;
            if (t is <= 0 or >= .45) continue;
            double fade = Math.Sin(Math.PI * t / .45);
            double hz = side == 0 ? 523.25 : 659.25;
            samples[i * 2 + side] = (float)(.006 * fade * fade * Math.Sin(Math.Tau * hz * t));
        }
        return n * 8;
    }

    public void Dispose()
    {
        try { _player?.Dispose(); }
        catch (COMException) { }
        finally { _bridge?.Dispose(); _player = null; _bridge = null; }
    }
}
