namespace UmiMic.Audio;

/// <summary>Shared by the live stream and private preview, including the peak limiter.</summary>
internal sealed class VoiceOutput(int percent)
{
    public const int LookAhead = 120;
    private readonly float[] _previous = new float[LookAhead];
    private readonly float[] _work = new float[VoiceProcessor.Frame];
    private readonly ToneProcessor _effect = new();
    private float _lastGain = Boost.Factor(percent);
    private float _previousLimit = 1, _limit = 1;

    internal (float Peak, float Limit) Process(ReadOnlySpan<float> source, Span<float> output,
        int gainPercent, VoiceTone tone, bool speech)
    {
        source.CopyTo(_work);
        _effect.Apply(_work, tone, speech);
        float gain = Boost.Factor(gainPercent);
        for (int i = 0; i < _work.Length; i++)
        {
            float t = (i + 1f) / VoiceProcessor.Frame;
            _work[i] *= _lastGain + (gain - _lastGain) * t;
        }
        _lastGain = gain;
        float minLimit = 1, outPeak = 0;
        for (var offset = 0; offset < VoiceProcessor.Frame; offset += LookAhead)
        {
            var block = _work.AsSpan(offset, LookAhead);
            float max = 0;
            foreach (var v in block) max = MathF.Max(max, MathF.Abs(v));
            var nextLimit = max > VoiceProcessor.Ceiling ? VoiceProcessor.Ceiling / max : 1f;
            // At both ends the gain is safe for the whole held block. Ramp down before
            // the transient reaches the output, and ease back over approximately 110 ms.
            var end = MathF.Min(MathF.Min(nextLimit, _previousLimit), _limit + 0.0225f * (1f - _limit));
            var step = (end - _limit) / LookAhead;
            for (var j = 0; j < LookAhead; j++)
            {
                var value = Math.Clamp(_previous[j] * (_limit + step * (j + 1)), -VoiceProcessor.Ceiling, VoiceProcessor.Ceiling);
                output[offset + j] = value;
                outPeak = MathF.Max(outPeak, MathF.Abs(value));
                _previous[j] = block[j];
            }
            _previousLimit = nextLimit;
            _limit = end;
            minLimit = MathF.Min(minLimit, end);
        }
        return (outPeak, minLimit);
    }

    public void Clear()
    {
        Array.Clear(_work);
        Array.Clear(_previous);
        _effect.Clear();
    }
}
