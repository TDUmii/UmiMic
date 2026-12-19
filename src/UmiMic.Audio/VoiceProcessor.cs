namespace UmiMic.Audio;

/// <summary>Percent means sample amplitude relative to the original input, before peak protection.</summary>
public static class Boost
{
    public const int Min = 100, Max = 1000, Default = 400;
    public static int Clamp(int percent) => Math.Clamp(percent, Min, Max);
    public static float Factor(int percent) => Clamp(percent) / 100f;
    public static float Db(float amplitude) => amplitude > 0f ? 20f * MathF.Log10(amplitude) : -120f;
}

public readonly record struct MeterFrame(float InputPeak, float OutputPeak, float InputRms, float AppliedLimit, float Speech);

/// <summary>Mono, 48 kHz, 10 ms blocks. All sample storage is allocated up front.</summary>
public sealed class VoiceProcessor : IDisposable
{
    public const int Rate = 48000, Frame = 480;
    public const float Ceiling = 0.84f;
    // Provide the speech detector with some context before releasing the start of a word.
    internal const int DelayFrames = 5;
    public const int LatencySamples = Frame * DelayFrames + VoiceOutput.LookAhead;
    private readonly VoiceOutput _output;
    private int _tone;
    private readonly float[] _delay = new float[Frame * DelayFrames];
    private readonly float[] _work = new float[Frame];
    private readonly float[] _highPassed = new float[Frame];
    private readonly float[] _focused = new float[Frame];
    private readonly NoiseModel? _model;
    private readonly VoiceFocus? _focus;
    private int _delayHead;
    private int _toneHold;
    private float _wet;
    internal ReadOnlySpan<float> VoiceBeforeTone => _work;
    internal bool ToneEngaged { get; private set; }
    private bool _disposed;
    private int _percent;
    private volatile bool _denoise;
    // A gentle second-order high-pass suppresses desk motion and low-frequency rumble.
    private float _z1, _z2;
    private static readonly float K = MathF.Tan(MathF.PI * 72f / Rate);
    private static readonly float B0 = 1f / (1f + MathF.Sqrt(2f) * K + K * K);
    private static readonly float A1 = 2f * (K * K - 1f) * B0;
    private static readonly float A2 = (1f - MathF.Sqrt(2f) * K + K * K) * B0;

    public int Percent { get => Volatile.Read(ref _percent); set => Volatile.Write(ref _percent, Boost.Clamp(value)); }
    public VoiceTone Tone { get => VoiceTone.Unpack(Volatile.Read(ref _tone)); set => Volatile.Write(ref _tone, value.Pack()); }
    public bool Denoise { get => _denoise; set => _denoise = value; }
    public bool FilterAvailable => _focus != null;
    public bool SpeechOpen => !Denoise || _focus == null || _focus.SpeechOpen;

    public VoiceProcessor(int percent, bool denoise, bool loadModel = true)
    {
        Percent = percent;
        _output = new VoiceOutput(Percent);
        _denoise = denoise;
        if (loadModel) _model = NoiseModel.TryCreate();
        if (_model != null) _focus = new VoiceFocus(_model);
        _wet = _focus != null && denoise ? 1f : 0f;
    }

    public MeterFrame Process(ReadOnlySpan<float> input, Span<float> output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (input.Length != Frame || output.Length != Frame) throw new ArgumentException("Expected exactly 480 samples.");
        var percent = Percent;
        float peak = 0, energy = 0;
        for (var i = 0; i < Frame; i++)
        {
            float x = float.IsFinite(input[i]) ? Math.Clamp(input[i], -1f, 1f) : 0;
            peak = MathF.Max(peak, MathF.Abs(x));
            energy += x * x;
            var hp = B0 * x + _z1;
            _z1 = -2f * B0 * x - A1 * hp + _z2;
            _z2 = B0 * x - A2 * hp;
            if (MathF.Abs(_z1) < 1e-26f) _z1 = 0;
            if (MathF.Abs(_z2) < 1e-26f) _z2 = 0;

            // Keep bypass and processed streams aligned for click-free live switching.
            _work[i] = _delay[_delayHead + i];
            _delay[_delayHead + i] = hp;
            _highPassed[i] = hp;
        }
        _delayHead = (_delayHead + Frame) % _delay.Length;
        _focus?.Apply(_highPassed, _focused);
        var wet = _focus != null && Denoise ? 1f : 0f;
        for (var i = 0; i < Frame; i++)
        {
            var t = (i + 1f) / Frame;
            float mix = _wet + (wet - _wet) * t;
            _work[i] = _work[i] * (1f - mix) + _focused[i] * mix;
        }
        _wet = wet;
        // The denoiser can open briefly on uncertain onsets so it does not lose a
        // syllable. Wait for stronger evidence before adding low-mid energy to it.
        float confidence = _focus?.Confidence ?? 0;
        if (confidence >= .72f || (_toneHold > 0 && confidence >= .35f)) _toneHold = 16;
        else if (_toneHold > 0) _toneHold--;
        ToneEngaged = wet == 0 || (_toneHold > 0 && _focus!.SpeechOpen);
        var (outPeak, minLimit) = _output.Process(_work, output, percent, Tone, ToneEngaged);

        return new MeterFrame(peak, outPeak, MathF.Sqrt(energy / Frame), minLimit, confidence);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _model?.Dispose();
        _output.Clear();
        Array.Clear(_delay);
        Array.Clear(_work);
        Array.Clear(_highPassed);
        Array.Clear(_focused);
        _focus?.Clear();
    }
}
