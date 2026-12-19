namespace UmiMic.Audio;

public enum SpeakerMode { Natural, Dialogue, Bass }

public readonly record struct SpeakerSettings(int Percent, SpeakerMode Mode, bool Leveling, int Balance)
{
    public const int Min = 100, Max = 400;
    public static SpeakerSettings Default => new(125, SpeakerMode.Natural, false, 0);
    public SpeakerSettings Validated => new(Math.Clamp(Percent, Min, Max),
        Mode is SpeakerMode.Bass or SpeakerMode.Dialogue ? Mode : SpeakerMode.Natural,
        Leveling, Math.Clamp(Balance, -100, 100));
    internal int Pack()
    {
        var v = Validated;
        return v.Percent | ((int)v.Mode << 10) | (v.Leveling ? 1 << 12 : 0) | ((v.Balance + 100) << 13);
    }
    internal static SpeakerSettings Unpack(int v) => new(v & 1023, (SpeakerMode)((v >> 10) & 3),
        (v & 4096) != 0, (v >> 13) - 100);
}

public readonly record struct SpeakerMeter(float Left, float Right, bool Limited);

/// <summary>48 kHz stereo. Both channels share gain reduction to keep the stereo image stable.</summary>
public sealed class SpeakerProcessor
{
    public const int Samples = VoiceProcessor.Frame * 2;
    public const float Ceiling = .88f;
    private const int Delay = 120 * 2;
    private readonly float[] _last = new float[Delay], _work = new float[Samples];
    private readonly Channel _left = new(), _right = new();
    private float _gain, _pan, _speech, _bass, _limit = 1, _previousLimit = 1, _comp = 1, _rms;
    private int _options;
    private int _start;
    public SpeakerSettings Settings
    {
        get => SpeakerSettings.Unpack(Volatile.Read(ref _options));
        set => Volatile.Write(ref _options, value.Pack());
    }

    public SpeakerProcessor(SpeakerSettings initial)
    {
        Settings = initial;
        _gain = Settings.Percent * .01f;
        _pan = Settings.Balance * .01f;
    }

    private sealed class Channel
    {
        private readonly ToneProcessor.Bell _mud = new(165, .72, -3.1), _presence = new(2250, .81, 3.5);
        private readonly ToneProcessor.Bell _low = new(108, .85, 4.6), _body = new(350, .95, -1.2);
        public float Process(float x, float speech, float bass)
        {
            float clear = _presence.Apply(_mud.Apply(x)), full = _body.Apply(_low.Apply(x));
            return x + (clear - x) * speech + (full - x) * bass;
        }
        public void Clear() { _mud.Clear(); _presence.Clear(); _low.Clear(); _body.Clear(); }
    }

    public SpeakerMeter Process(ReadOnlySpan<float> stereo, Span<float> output)
    {
        if (stereo.Length != Samples || output.Length != Samples) throw new ArgumentException("Expected 10 ms of stereo PCM.");
        var cfg = Settings;
        float gain = cfg.Percent * .01f, pan = cfg.Balance * .01f;
        float speech = cfg.Mode == SpeakerMode.Dialogue ? 1 : 0, bass = cfg.Mode == SpeakerMode.Bass ? 1 : 0;
        float energy = 0;
        for (int i = 0; i < Samples; i += 2)
        {
            float t = (i + 2f) / Samples;
            float clear = _speech + t * (speech - _speech), full = _bass + t * (bass - _bass);
            float l = _left.Process(Safe(stereo[i]), clear, full);
            float r = _right.Process(Safe(stereo[i + 1]), clear, full);
            energy += l * l + r * r;
            float balance = _pan + t * (pan - _pan);
            float volume = _gain + t * (gain - _gain);
            _work[i] = l * volume * Math.Min(1, 1 - balance);
            _work[i + 1] = r * volume * Math.Min(1, 1 + balance);
        }
        _speech = speech;
        _bass = bass;
        _pan = pan;
        _gain = gain;
        float rms = MathF.Sqrt(energy / Samples);
        _rms += (rms - _rms) * (rms > _rms ? .43f : .037f);
        if (_rms < 1e-12f) _rms = 0;
        float goal = cfg.Leveling && _rms > .001f ? Math.Clamp(MathF.Pow(.092f / _rms, .43f), .42f, 1.78f) : 1;
        float comp = _comp + (goal - _comp) * (!cfg.Leveling ? 1 : goal < _comp ? .35f : .035f);
        for (int i = 0; i < Samples; i += 2)
        {
            float t = (i + 2f) / Samples;
            float factor = (_comp + t * (comp - _comp)) * Math.Min(1, (_start + t) / 18);
            _work[i] *= factor;
            _work[i + 1] *= factor;
        }
        _start = Math.Min(18, _start + 1);
        _comp = comp;
        float peakL = 0, peakR = 0, minimum = 1;
        for (int start = 0; start < Samples; start += Delay)
        {
            var segment = _work.AsSpan(start, Delay);
            float peak = 0;
            foreach (var v in segment) peak = Math.Max(peak, Math.Abs(v));
            float wanted = peak > Ceiling ? Ceiling / peak : 1;
            float end = Math.Min(Math.Min(_previousLimit, wanted), _limit + .024f * (1 - _limit));
            for (int i = 0; i < Delay; i += 2)
            {
                float factor = _limit + (end - _limit) * ((i + 2f) / Delay);
                float l = Math.Clamp(_last[i] * factor, -Ceiling, Ceiling);
                float r = Math.Clamp(_last[i + 1] * factor, -Ceiling, Ceiling);
                output[start + i] = l;
                output[start + i + 1] = r;
                peakL = Math.Max(peakL, Math.Abs(l));
                peakR = Math.Max(peakR, Math.Abs(r));
            }
            segment.CopyTo(_last);
            _previousLimit = wanted;
            _limit = end;
            minimum = Math.Min(minimum, end);
        }
        return new(peakL, peakR, minimum < .94f);
    }

    private static float Safe(float v) => float.IsFinite(v) ? Math.Clamp(v, -1f, 1f) : 0;
    public void Clear()
    {
        _left.Clear(); _right.Clear();
        Array.Clear(_last); Array.Clear(_work);
        _limit = _previousLimit = _comp = 1;
        _rms = 0;
        _start = 0;
    }
}
