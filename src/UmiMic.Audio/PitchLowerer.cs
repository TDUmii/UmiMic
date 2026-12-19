using System.Runtime.CompilerServices;

namespace UmiMic.Audio;

/// <summary>
/// Streaming pitch-synchronous overlap-add. Read voiced samples slightly more slowly,
/// then crossfade forward by one estimated pitch period. Both read heads move at the
/// same speed. There is no output queue and no cumulative change in speaking speed.
/// Aperiodic sounds (especially consonants) use the unshifted path.
/// </summary>
internal sealed class PitchLowerer
{
    private const int Frame = VoiceProcessor.Frame, Hop = Frame / 2;
    private const int History = 2048, Decimate = 6, LowFrame = Frame / Decimate;
    private const int LowHistory = 288, Window = 136, MinLag = 20, MaxLag = 116;
    private readonly float[] _wave = new float[History + Frame];
    private readonly float[] _analysis = new float[LowHistory + LowFrame];
    private readonly float[] _correlation = new float[MaxLag + 2];
    private float _lp1, _lp2, _lp3, _pitchPeriod, _delay, _skip, _wet, _step;
    private int _crossLength, _crossPos, _unvoiced;
    private bool _running;

    public void Apply(Span<float> frame, float amount)
    {
        if (amount <= 0 && _wet == 0)
        {
            if (_running) Clear();
            return;
        }
        _running = true;
        _wave.AsSpan(Frame, History).CopyTo(_wave);
        frame.CopyTo(_wave.AsSpan(History));
        _analysis.AsSpan(LowFrame, LowHistory).CopyTo(_analysis);
        // Coarse pitch analysis at 8 kHz. Use the full 48 kHz waveform for synthesis.
        for (int i = 0; i < Frame; i++)
        {
            _lp1 += .225f * (frame[i] - _lp1);
            _lp2 += .225f * (_lp1 - _lp2);
            _lp3 += .225f * (_lp2 - _lp3);
            if ((i + 1) % Decimate == 0) _analysis[LowHistory + i / Decimate] = _lp3;
        }
        if (MathF.Abs(_lp1) < 1e-22f) _lp1 = 0;
        if (MathF.Abs(_lp2) < 1e-22f) _lp2 = 0;
        if (MathF.Abs(_lp3) < 1e-22f) _lp3 = 0;

        float speed = 1f - MathF.Pow(2f, -VoiceTone.MaxSemitones * amount / 12f);
        for (int offset = 0; offset < Frame; offset += Hop)
        {
            float period = Estimate(LowHistory + (offset + Hop) / Decimate);
            if (period > 0)
            {
                _pitchPeriod = period;
                _unvoiced = 0;
            }
            else _unvoiced = Math.Min(3, _unvoiced + 1);
            bool shift = amount > 0 && _pitchPeriod > 0 && _unvoiced < 2;
            if (!shift && _wet == 0) { ResetHeads(); continue; }

            float nextWet = Math.Clamp(_wet + (shift ? .65f : -.75f), 0, 1);
            float nextStep = shift ? _step + Math.Clamp(speed - _step, -.045f, .045f) : _step;
            for (int i = 0; i < Hop; i++)
            {
                int k = offset + i, at = History + k;
                float t = (i + 1f) / Hop;
                if (_crossLength == 0 && _delay >= _pitchPeriod + 1)
                {
                    _skip = Align(at, _pitchPeriod);
                    _crossLength = Math.Clamp((int)(_skip * .90f), 120, 480);
                    _crossPos = 0;
                }
                float sample = Read(at, _delay);
                if (_crossLength != 0)
                {
                    float u = ++_crossPos / (float)_crossLength;
                    float blend = u * u * (3 - 2 * u);
                    sample += (Read(at, _delay - _skip) - sample) * blend;
                    if (_crossPos >= _crossLength)
                    {
                        _delay -= _skip;
                        _crossLength = 0;
                    }
                }
                _delay = Math.Min(1024, _delay + _step + (nextStep - _step) * t);
                frame[k] += (sample - frame[k]) * (_wet + (nextWet - _wet) * t);
            }
            _wet = nextWet;
            _step = nextStep;
            if (_wet == 0) ResetHeads();
        }
    }

    private float Estimate(int end)
    {
        int start = end - Window;
        float energy = 0;
        for (int i = start; i < end; i++) energy += _analysis[i] * _analysis[i];
        if (energy < Window * 1e-9f) return 0;
        float best = 0;
        for (int lag = MinLag - 1; lag <= MaxLag + 1; lag++)
        {
            float other = 0, dot = 0;
            for (int i = start; i < end; i++)
            {
                float z = _analysis[i - lag];
                other += z * z;
                dot += _analysis[i] * z;
            }
            _correlation[lag] = 2 * dot / (energy + other);
        }
        // Reject broad, non-periodic noise. Prefer the first strong peak to avoid
        // jumping to two or three times the period on vowels with many harmonics.
        for (int lag = MinLag; lag <= MaxLag; lag++)
            if (Peak(lag)) best = MathF.Max(best, _correlation[lag]);
        if (best < (_wet > 0 ? .44f : .58f)) return 0;
        for (int lag = MinLag; lag <= MaxLag; lag++)
        {
            if (!Peak(lag) || _correlation[lag] < best - .078f) continue;
            float a = _correlation[lag - 1], b = _correlation[lag], c = _correlation[lag + 1];
            float delta = Math.Clamp(.5f * (c - a) / MathF.Max(2 * b - a - c, 1e-7f), -.5f, .5f);
            return (lag + delta) * Decimate;
        }
        return 0;
    }

    private bool Peak(int i) => _correlation[i] > _correlation[i - 1] && _correlation[i] >= _correlation[i + 1];

    // Refine the splice on the actual waveform, important during a changing vowel.
    private float Align(int at, float period)
    {
        int origin = at - (int)MathF.Ceiling(_delay);
        int radius = Math.Clamp((int)(period * .06f), 6, 32);
        int first = (int)period - radius, last = Math.Min((int)_delay, (int)period + radius);
        float best = -2, chosen = period;
        for (int lag = first; lag <= last; lag++)
        {
            float e = 1e-15f, dot = 0;
            for (int i = origin - 239; i <= origin; i += 3)
            {
                float a = _wave[i], b = _wave[i + lag];
                dot += a * b;
                e += a * a + b * b;
            }
            float score = 2 * dot / e - .0004f * MathF.Abs(lag - period);
            if (score > best) { best = score; chosen = lag; }
        }
        return MathF.Abs(chosen - period) <= 1 ? period : chosen;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float Read(int pos, float delay)
    {
        int whole = (int)delay;
        int i = pos - whole;
        return _wave[i] + (_wave[i - 1] - _wave[i]) * (delay - whole);
    }

    private void ResetHeads()
    {
        _pitchPeriod = _delay = _skip = _step = _wet = 0;
        _crossLength = _crossPos = _unvoiced = 0;
    }

    public void Clear()
    {
        ResetHeads();
        Array.Clear(_wave);
        Array.Clear(_analysis);
        Array.Clear(_correlation);
        _lp1 = _lp2 = _lp3 = 0;
        _running = false;
    }
}
