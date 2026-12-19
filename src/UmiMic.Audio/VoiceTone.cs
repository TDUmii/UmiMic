namespace UmiMic.Audio;

public enum ToneMode { Natural, Warm, Deep }

/// <summary>The two controls travel together across the UI/audio thread boundary.</summary>
public readonly record struct VoiceTone(ToneMode Mode, int Amount)
{
    public const int DefaultAmount = 50;
    public const int MaxSemitones = 3;
    public VoiceTone Validated => new(Mode is ToneMode.Warm or ToneMode.Deep ? Mode : ToneMode.Natural,
        Math.Clamp(Amount, 0, 100));
    internal int Pack() => ((int)Validated.Mode << 8) | Validated.Amount;
    internal static VoiceTone Unpack(int value) => new((ToneMode)(value >> 8), value & 255);
    public float Semitones => Mode == ToneMode.Deep ? -MaxSemitones * Math.Clamp(Amount, 0, 100) / 100f : 0f;
}

/// <summary>All tone processing follows the denoiser, ahead of gain and peak limiting.
/// Process a single continuous stream and ramp the effect as the controls move.</summary>
internal sealed class ToneProcessor
{
    private readonly PitchLowerer _pitch = new();
    private readonly Bell _rumble = new(77, .80, -3.4);
    private readonly Bell _body = new(207, .92, 4.8);
    private readonly Bell _box = new(580, .95, -1.65);
    private readonly Bell _edge = new(7150, .78, -1.7);
    private float _warmth;

    public void Apply(Span<float> voice, VoiceTone tone, bool speech)
    {
        float amount = speech ? tone.Amount * .01f : 0;
        float depth = tone.Mode == ToneMode.Deep ? amount : 0;
        _pitch.Apply(voice, depth);
        float target = tone.Mode == ToneMode.Warm ? amount : .65f * depth;
        if (target == 0 && _warmth == 0) return;
        float end = _warmth + Math.Clamp(target - _warmth, -.50f, .50f);
        float step = (end - _warmth) / voice.Length;
        for (int i = 0; i < voice.Length; i++)
        {
            float dry = voice[i];
            // Restrict warmth to the low mids. A broad bass shelf would also amplify wind.
            float warm = .947f * _edge.Apply(_box.Apply(_body.Apply(_rumble.Apply(dry))));
            voice[i] = dry + (warm - dry) * (_warmth + step * (i + 1));
        }
        _warmth = end;
        if (end == 0) ClearEq();
    }

    private void ClearEq()
    {
        _rumble.Clear();
        _body.Clear();
        _box.Clear();
        _edge.Clear();
    }

    public void Clear()
    {
        _warmth = 0;
        ClearEq();
        _pitch.Clear();
    }

    internal sealed class Bell
    {
        private readonly double _b0, _b1, _b2, _a2;
        private double _z1, _z2;

        public Bell(double hz, double q, double gainDb)
        {
            double w = Math.Tau * hz / VoiceProcessor.Rate;
            double a = Math.Pow(10, gainDb / 40);
            double alpha = Math.Sin(w) / (2 * q);
            double norm = 1 / (1 + alpha / a);
            _b0 = (1 + alpha * a) * norm;
            _b1 = -2 * Math.Cos(w) * norm;
            _b2 = (1 - alpha * a) * norm;
            _a2 = (1 - alpha / a) * norm;
        }

        public float Apply(float x)
        {
            double y = x * _b0 + _z1;
            _z1 = _b1 * (x - y) + _z2;
            _z2 = _b2 * x - _a2 * y;
            if (Math.Abs(_z1) < 1e-25) _z1 = 0;
            if (Math.Abs(_z2) < 1e-25) _z2 = 0;
            return (float)y;
        }

        public void Clear() => _z1 = _z2 = 0;
    }
}
