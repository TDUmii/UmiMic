namespace UmiMic.Audio;

/// <summary>Wind-protected, speech-prioritized signal. The detector listens to the
/// input before neural denoising so RNNoise musical artifacts cannot open the gate.</summary>
internal sealed class VoiceFocus
{
    private const int Frame = VoiceProcessor.Frame;
    private readonly SpeechDetector _vad = new();
    private readonly NoiseModel _model;
    private readonly float[] _networkIn = new float[Frame], _networkOut = new float[Frame];
    private readonly float[] _cleanDelay = new float[(VoiceProcessor.DelayFrames - 2) * Frame];
    private readonly float[] _protectedDelay = new float[VoiceProcessor.DelayFrames * Frame];
    private readonly WindFilter _wind = new();
    private int _cleanIndex, _rawIndex, _hold, _windows;
    private float _opening = .015f, _balance, _rnConfidence, _lastSpeech;
    private float _residualLow, _confidence, _lastUpper, _detail, _retainedAverage;
    private float _ambient, _ambientHigh;
    private int _quietFrames;
    private bool _talking;
    public float Confidence => _lastSpeech;
    public bool SpeechOpen => _talking || _opening > .40f;

    public VoiceFocus(NoiseModel model) => _model = model;

    public void Apply(ReadOnlySpan<float> highPassed, Span<float> output)
    {
        var protectedVoice = _protectedDelay.AsSpan(_rawIndex, Frame);
        var delayedClean = _cleanDelay.AsSpan(_cleanIndex, Frame);
        _wind.Process(highPassed, _networkIn, _confidence);
        float probability = _vad.Push48k(_networkIn);
        for (int i = 0; i < Frame; i++) _networkIn[i] *= 65536f;
        var rn = _model.Process(_networkIn, _networkOut);
        _rnConfidence = MathF.Max(rn, .86f * _rnConfidence);
        _lastSpeech = probability;

        if (_vad.Windows != _windows)
        {
            _windows = _vad.Windows;
            // A softer continuation threshold and a short hold preserve syllable endings.
            bool speaking = probability >= .46f || (probability >= .21f && _rnConfidence > .70f && _windows >= 3)
                || (_talking && probability > .15f);
            if (speaking)
            {
                _talking = true;
                _hold = 19;
            }
        }
        if (_hold > 0) _hold--;
        else _talking = false;

        float eVoice = 0, eSource = 0, upperEnergy = 0, highPeak = 0;
        for (int i = 0; i < Frame; i++)
        {
            eVoice += delayedClean[i] * delayedClean[i];
            eSource += protectedVoice[i] * protectedVoice[i];
            _lastUpper += .159f * (protectedVoice[i] - _lastUpper);
            var upper = protectedVoice[i] - _lastUpper;
            upperEnergy += upper * upper;
            highPeak = MathF.Max(highPeak, MathF.Abs(upper));
        }
        // Track noise during pauses only, independently for the speech and upper bands.
        // A very short loud event (e.g. a keystroke) must not raise the learned floor.
        var sourceRms = MathF.Sqrt(eSource / Frame);
        var highRms = MathF.Sqrt(upperEnergy / Frame);
        if (!_talking && probability < .10f && sourceRms > .000004f)
        {
            var speed = _quietFrames < 10 ? 1f / (++_quietFrames) : .018f;
            _ambient += speed * (MathF.Min(sourceRms, MathF.Max(_ambient * 2f, .0003f)) - _ambient);
            _ambientHigh += speed * (MathF.Min(highRms, MathF.Max(_ambientHigh * 2f, .0001f)) - _ambientHigh);
        }
        float retained = MathF.Sqrt(eVoice / (eSource + 1e-15f));
        _retainedAverage += .33f * (MathF.Min(1f, retained) - _retainedAverage);
        _confidence = MathF.Max(probability, _confidence * .936f);
        // RNNoise can hear an onset one VAD window earlier. Only grant a partial
        // opening if both voiced energy and either dynamics or probability agree.
        bool onset = !_talking && _rnConfidence > .86f && _retainedAverage > .48f
            && probability > .090f && sourceRms > _ambient * 1.35f;
        // A voiced fricative needs some upper-band detail that the neural filter can
        // erase. Restore it from the wind-protected residual, never from raw bass.
        float detailTarget = 0f, dryTarget = 0f;
        if (_talking || onset)
        {
            float speechQuality = Math.Clamp((_retainedAverage - .13f) * 1.9f, 0f, 1f);
            float presence = Math.Clamp(_confidence * 1.7f, .54f, 1f);
            float highSnr = Math.Clamp((highRms / (_ambientHigh + .000006f) - 1f) * .5f, 0, 1);
            bool transient = highPeak > highRms * 6.2f;
            detailTarget = (.11f + .25f * highSnr) * presence * (transient ? .14f : 1f);
            dryTarget = (.035f + .095f * speechQuality) * (1f - .86f * _wind.Strength) * presence;
            if (transient) dryTarget *= .30f;
        }
        float detail = _detail + (detailTarget - _detail) * (detailTarget < _detail ? .8f : .57f);
        float balance = _balance + (dryTarget - _balance) * .55f;
        float gateTarget = _talking ? 1f : onset ? .68f : .015f;
        float gate = _opening + (gateTarget - _opening) * (gateTarget > _opening ? .99f : .23f);
        if (MathF.Abs(gate - gateTarget) < .000001f) gate = gateTarget;
        if (balance < 1e-8f) balance = 0;
        for (int i = 0; i < Frame; i++)
        {
            float t = (i + 1f) / Frame;
            float dry = _balance + (balance - _balance) * t;
            float open = _opening + (gate - _opening) * t;
            var residual = protectedVoice[i] - delayedClean[i];
            _residualLow += .126f * (residual - _residualLow);
            float high = _detail + (detail - _detail) * t;
            var filtered = delayedClean[i] + dry * _residualLow + high * (residual - _residualLow);
            output[i] = filtered * open;
            protectedVoice[i] = _networkIn[i] * (1f / 65536);
            var value = _networkOut[i] * (1f / 65536);
            delayedClean[i] = float.IsFinite(value) ? value : 0f;
        }
        _balance = balance;
        _detail = detail > 1e-8f ? detail : 0f;
        if (MathF.Abs(_residualLow) < 1e-24f) _residualLow = 0f;
        if (MathF.Abs(_lastUpper) < 1e-24f) _lastUpper = 0f;
        _opening = gate;
        _rawIndex = (_rawIndex + Frame) % _protectedDelay.Length;
        _cleanIndex = (_cleanIndex + Frame) % _cleanDelay.Length;
    }

    public void Clear()
    {
        _vad.Clear();
        Array.Clear(_cleanDelay);
        Array.Clear(_protectedDelay);
        Array.Clear(_networkIn);
        Array.Clear(_networkOut);
    }
}

/// <summary>Adaptive low cut following the permanent 72 Hz stage. Strong pressure
/// fluctuations push the cutoff up temporarily. No user-specific frequency notches.</summary>
internal sealed class WindFilter
{
    private const double Rate = VoiceProcessor.Rate;
    private double _lp1, _lp2, _z1, _z2, _low, _wide;
    private const double A = .014943989; // 115 Hz low pass, 48 kHz
    public float Strength { get; private set; }

    public void Process(ReadOnlySpan<float> input, Span<float> output, float speech = 0)
    {
        double rumble = 0, all = 0;
        foreach (float sample in input)
        {
            _lp1 += A * (sample - _lp1);
            _lp2 += A * (_lp1 - _lp2);
            rumble += _lp2 * _lp2;
            all += sample * sample;
        }
        _low += .4 * (rumble - _low);
        _wide += .4 * (all - _wide);
        var ratio = _low / (_wide + 1e-10);
        var target = (float)Math.Clamp((ratio - .048) / .23, 0, 1);
        Strength += (target - Strength) * (target > Strength ? .37f : .041f);
        if (Strength < 1e-8f) Strength = 0f;
        // Keep the fundamental of low voices. Only sustained, dominant rumble
        // warrants the steepest cut while the speech detector is confident.
        double windOnly = Math.Clamp((ratio - .18) * 5.0, 0, 1);
        double cutoff = 68 + 100 * Strength * (1 - .65 * speech * (1 - windOnly));
        double k = Math.Tan(Math.PI * cutoff / Rate);
        double b = 1 / (1 + Math.Sqrt(2) * k + k * k);
        double a1 = 2 * (k * k - 1) * b;
        double a2 = (1 - Math.Sqrt(2) * k + k * k) * b;
        for (int i = 0; i < input.Length; i++)
        {
            var x = input[i];
            var y = b * x + _z1;
            _z1 = -2 * b * x - a1 * y + _z2;
            _z2 = b * x - a2 * y;
            output[i] = (float)y;
        }
        if (Math.Abs(_lp1) < 1e-24) _lp1 = 0;
        if (Math.Abs(_lp2) < 1e-24) _lp2 = 0;
        if (Math.Abs(_z1) < 1e-24) _z1 = 0;
        if (Math.Abs(_z2) < 1e-24) _z2 = 0;
        if (_wide < 1e-24) _wide = _low = 0;
    }
}
