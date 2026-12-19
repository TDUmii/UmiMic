using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace UmiMic.Audio;

/// <summary>Local, time-limited A/B sample. Neither audio nor analysis is written to disk.</summary>
public sealed class TrialClip : IDisposable
{
    public const int Seconds = 5;
    private readonly float[] _original = new float[VoiceProcessor.Rate * Seconds];
    private readonly float[] _processed = new float[VoiceProcessor.Rate * Seconds];
    // Include the initial silence and the 10 ms flush block. Replaying the same
    // pre-limiter frames keeps trial and live processing sample-aligned.
    private readonly float[] _basis = new float[VoiceProcessor.Rate * Seconds +
        VoiceProcessor.Frame * (VoiceProcessor.DelayFrames + 1)];
    private readonly bool[] _speechOpen = new bool[Seconds * 100 + VoiceProcessor.DelayFrames + 1];
    private readonly float[] _levels = new float[Seconds * 100];
    private readonly float[] _voice = new float[Seconds * 100];
    private float[]? _comparison;
    private bool _usesDetection;
    private int _length;
    private int _written;
    private bool _disposed;
    public int Count => Volatile.Read(ref _length);
    public bool Complete => Volatile.Read(ref _written) >= _original.Length;
    public double Progress => Math.Min(1d, Count / (double)_original.Length);
    public int? RecommendedPercent { get; private set; }

    internal void Append(ReadOnlySpan<float> input, ReadOnlySpan<float> output, MeterFrame meter, bool usesDetection = false,
        ReadOnlySpan<float> beforeTone = default, bool speechOpen = true)
    {
        if (_disposed || Complete) return;
        var n = _length;
        if (!beforeTone.IsEmpty)
        {
            beforeTone.CopyTo(_basis.AsSpan(n, VoiceProcessor.Frame));
            _speechOpen[n / VoiceProcessor.Frame] = speechOpen;
        }
        if (n < _original.Length)
        {
            input.CopyTo(_original.AsSpan(n));
            _levels[n / VoiceProcessor.Frame] = meter.InputRms;
            _voice[n / VoiceProcessor.Frame] = meter.Speech;
            _usesDetection |= usesDetection;
        }
        var from = n - VoiceProcessor.LatencySamples;
        var offset = Math.Max(-from, 0);
        if (offset < output.Length)
        {
            var begin = Math.Max(0, from);
            int size = Math.Min(output.Length - offset, _processed.Length - begin);
            output.Slice(offset, size).CopyTo(_processed.AsSpan(begin));
            if (begin + size == _processed.Length)
                RecommendedPercent = _usesDetection ? SuggestSpeech(_levels, _voice) : Suggest(_levels);
            Volatile.Write(ref _written, begin + size);
        }
        Volatile.Write(ref _length, n + input.Length);
    }

    internal TrialToneStream OpenToneStream(int percent, VoiceTone tone)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Complete) throw new InvalidOperationException("Chưa thu xong bản thử.");
        return new TrialToneStream(_basis, _speechOpen, percent, tone);
    }

    public TrialPlayer ListenTone(int percent, VoiceTone tone, string? output = null) => new(OpenToneStream(percent, tone), output);

    internal static int? SuggestSpeech(ReadOnlySpan<float> rms, ReadOnlySpan<float> speech)
    {
        if (rms.Length != speech.Length || rms.Length < 30) return null;
        Span<float> voice = stackalloc float[rms.Length];
        int count = 0;
        for (int i = 0; i < rms.Length; i++)
            if (speech[i] > .55f && rms[i] > .00020f) voice[count++] = rms[i];
        if (count < 20) return null;
        voice[..count].Sort();
        var level = voice[(int)(count * .85f)];
        return Boost.Clamp((int)Math.Round(.1122f / level * 4) * 25);
    }

    // Produce the unfiltered comparison at exactly the same gain and limiter settings.
    // Only run after capture has stopped. No second device is opened.
    internal ReadOnlySpan<float> Comparison(int percent)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Complete) throw new InvalidOperationException("Chưa thu xong bản thử.");
        if (_comparison != null) return _comparison;
        _comparison = new float[_original.Length];
        using var dry = new VoiceProcessor(percent, false, loadModel: false);
        const int block = VoiceProcessor.Frame;
        Span<float> silence = stackalloc float[block];
        Span<float> result = stackalloc float[block];
        silence.Clear();
        for (int n = 0; n < _original.Length + VoiceProcessor.LatencySamples; n += block)
        {
            dry.Process(n < _original.Length ? _original.AsSpan(n, block) : silence, result);
            int start = n - VoiceProcessor.LatencySamples;
            int skip = Math.Max(0, -start);
            if (skip >= block) continue;
            int pos = Math.Max(0, start);
            int amount = Math.Min(block - skip, _comparison.Length - pos);
            result.Slice(skip, amount).CopyTo(_comparison.AsSpan(pos));
        }
        result.Clear();
        return _comparison;
    }

    public TrialPlayer ListenUnfiltered(int percent, string? output = null)
    {
        Comparison(percent);
        return new TrialPlayer(_comparison!, output);
    }

    internal static int? Suggest(ReadOnlySpan<float> rms)
    {
        if (rms.Length < 10) return null;
        Span<float> values = stackalloc float[rms.Length];
        rms.CopyTo(values);
        values.Sort();
        var floor = values[values.Length / 6];
        var voice = values[(int)(values.Length * .90)];
        if (voice < .00040f || voice < floor * 1.65f) return null;
        var gain = 0.1122f / voice;
        return Boost.Clamp((int)Math.Round(gain * 4) * 25);
    }

    public TrialPlayer Listen(bool boosted, string? output = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!Complete) throw new InvalidOperationException("Hãy nói hết 5 giây trước khi nghe lại.");
        return new TrialPlayer(boosted ? _processed : _original, output);
    }

    internal ReadOnlySpan<float> Original => _original;
    internal ReadOnlySpan<float> Processed => _processed;

    public void Dispose()
    {
        _disposed = true;
        Array.Clear(_original);
        Array.Clear(_processed);
        Array.Clear(_basis);
        Array.Clear(_speechOpen);
        Array.Clear(_levels);
        Array.Clear(_voice);
        if (_comparison != null) Array.Clear(_comparison);
        _comparison = null;
        _length = _written = 0;
        RecommendedPercent = null;
    }
}

/// <summary>Reuses the recorded denoised frames. Changing tone does not restart
/// playback, open the microphone or change the current position in the sentence.</summary>
internal sealed class TrialToneStream(float[] basis, bool[] speech, int percent, VoiceTone initial) : IDisposable
{
    private const int Frame = VoiceProcessor.Frame;
    private readonly VoiceOutput _engine = new(percent);
    private readonly float[] _block = new float[Frame];
    private int _control = initial.Pack();
    private int _input, _pos = Frame, _remaining = TrialClip.Seconds * VoiceProcessor.Rate;
    private bool _disposed;
    public VoiceTone Tone { set => Volatile.Write(ref _control, value.Pack()); }

    internal int Read(Span<float> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int total = Math.Min(_remaining, destination.Length);
        for (int written = 0; written < total;)
        {
            if (_pos == Frame)
            {
                var tone = VoiceTone.Unpack(Volatile.Read(ref _control));
                _engine.Process(basis.AsSpan(_input, Frame), _block, percent, tone, speech[_input / Frame]);
                _pos = Math.Clamp(VoiceProcessor.LatencySamples - _input, 0, Frame);
                _input += Frame;
                if (_pos == Frame) continue;
            }
            int n = Math.Min(Frame - _pos, total - written);
            _block.AsSpan(_pos, n).CopyTo(destination[written..]);
            _pos += n;
            written += n;
        }
        _remaining -= total;
        return total;
    }

    public void Dispose()
    {
        _disposed = true;
        Array.Clear(_block);
        _engine.Clear();
    }
}

public sealed class TrialPlayer : IDisposable
{
    private readonly MMDevice _device;
    private readonly WasapiOut? _player;
    private volatile bool _done;
    public bool Done => _done;
    public Exception? Error { get; private set; }

    private readonly Preview _source;
    public VoiceTone Tone { set { if (_source.Stream != null) _source.Stream.Tone = value; } }

    private sealed class Preview(float[]? samples, TrialToneStream? stream) : IWaveProvider
    {
        public TrialToneStream? Stream { get; } = stream;
        private int _pos;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(VoiceProcessor.Rate, 2);
        public int Read(byte[] buffer, int offset, int count)
        {
            var outSamples = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, count));
            const int length = TrialClip.Seconds * VoiceProcessor.Rate;
            int n = Math.Min(outSamples.Length / 2, length - _pos);
            Span<float> block = stackalloc float[VoiceProcessor.Frame];
            int written = 0;
            while (written < n)
            {
                int countMono = Math.Min(block.Length, n - written);
                var source = block[..countMono];
                if (Stream != null) Stream.Read(source);
                else samples!.AsSpan(_pos, countMono).CopyTo(source);
                for (int i = 0; i < countMono; i++)
                {
                    float fade = Math.Min(1, Math.Min(_pos, length - _pos) / 240f);
                    float sample = Math.Clamp(source[i] * .55f * fade, -.48f, .48f);
                    outSamples[2 * written] = outSamples[2 * written + 1] = sample;
                    written++;
                    _pos++;
                }
            }
            block.Clear();
            return n * 8;
        }
    }

    internal TrialPlayer(float[] samples, string? output = null) : this(new Preview(samples, null), output) { }
    internal TrialPlayer(TrialToneStream stream, string? output = null) : this(new Preview(null, stream), output) { }
    private TrialPlayer(Preview source, string? output)
    {
        _source = source;
        using var devices = new MMDeviceEnumerator();
        _device = output == null ? devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) : devices.GetDevice(output);
        try
        {
            if (!SpeakerDevices.IsPhysical(_device))
                throw new InvalidOperationException("Chọn loa hoặc tai nghe thật làm đầu ra mặc định trước khi nghe thử.");
            _player = new WasapiOut(_device, AudioClientShareMode.Shared, true, 40);
            _player.Init(source);
            _player.PlaybackStopped += (_, args) => { Error = args.Exception; _done = true; };
            _player.Play();
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        try { _player?.Dispose(); }
        finally { _device.Dispose(); _source.Stream?.Dispose(); _done = true; }
    }
}
