using NAudio.Wave;
using System.Runtime.InteropServices;

namespace UmiMic.Audio;

/// <summary>Small clock-adapting FIFO. A late device never causes minutes of stale voice to queue.</summary>
internal sealed class LiveBuffer : IWaveProvider
{
    private const int Frame = VoiceProcessor.Frame;
    private const int Size = Frame * 12;
    private readonly float[] _data = new float[Size];
    private readonly object _sync = new();
    private int _read, _count;
    private bool _ready;
    private double _position, _error;
    public int Underruns { get; private set; }
    public int Dropped { get; private set; }
    public int BufferedSamples { get { lock (_sync) return _count; } }
    public long LastReadTick { get; private set; }
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(VoiceProcessor.Rate, 2);

    public void Write(ReadOnlySpan<float> samples)
    {
        if (samples.Length != Frame) throw new ArgumentException("A single 10 ms block is required");
        lock (_sync)
        {
            if (_count > 7 * Frame)
            {
                _read = (_read + _count - 2 * Frame) % Size;
                _count = Frame * 2;
                _position = _error = 0;
                Dropped++;
            }
            var start = (_read + _count) % Size;
            var chunk = Math.Min(Size - start, samples.Length);
            samples[..chunk].CopyTo(_data.AsSpan(start));
            samples[chunk..].CopyTo(_data);
            _count += Frame;
        }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        var dst = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, count));
        dst.Clear();
        int requested = dst.Length / 2;
        lock (_sync)
        {
            LastReadTick = Environment.TickCount64;
            if (!_ready)
            {
                if (_count < Math.Max(2 * Frame, requested + 1)) return count;
                _ready = true;
            }
            // A very small rate correction compensates for independent USB and cable clocks.
            // Filter scheduling jitter so that it cannot modulate the pitch from packet to packet.
            _error += 0.01 * ((_count - requested - Frame * 1.5) / Frame - _error);
            double stride = 1 + Math.Clamp(_error * .00060, -.0025, .0025);
            for (int i = 0; i < requested; i++)
            {
                if (_count < 2)
                {
                    Underruns++;
                    _ready = false;
                    _error = _position = 0;
                    break;
                }
                var a = _data[_read];
                float value = a + (_data[(_read + 1) % Size] - a) * (float)_position;
                dst[2 * i] = dst[2 * i + 1] = value;
                _position += stride;
                int advance = (int)_position;
                _position -= advance;
                _read = (_read + advance) % Size;
                _count -= advance;
            }
        }
        return count;
    }

    public void Clear()
    {
        lock (_sync)
        {
            _read = _count = 0;
            _ready = false;
            _error = _position = 0;
            Array.Clear(_data);
        }
    }
}
