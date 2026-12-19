using UmiMic.Audio;
using Xunit;

namespace UmiMic.Tests;

public sealed class ToneTests
{
    private const int Rate = VoiceProcessor.Rate, Frame = VoiceProcessor.Frame;

    private static void Generate(Span<float> dst, int block, double hz, double amplitude = .025)
    {
        for (int i = 0; i < dst.Length; i++)
            dst[i] = (float)(amplitude * Math.Sin((block * Frame + i) * Math.Tau * hz / Rate));
    }

    private static float[] Steady(double frequency, ToneMode mode, int amount)
    {
        using var p = new VoiceProcessor(300, false, false) { Tone = new(mode, amount) };
        var output = new float[Rate * 2];
        Span<float> input = stackalloc float[Frame];
        for (int i = -25; i < 200; i++)
        {
            Generate(input, i, frequency);
            p.Process(input, output.AsSpan(Math.Max(i, 0) * Frame, Frame));
        }
        return output;
    }

    private static double Frequency(ReadOnlySpan<float> data)
    {
        double first = 0, last = 0;
        int count = 0;
        for (int i = 1; i < data.Length; i++)
            if (data[i - 1] < 0 && data[i] >= 0)
            {
                last = i - data[i] / (data[i] - data[i - 1]);
                if (count++ == 0) first = last;
            }
        Assert.True(count > 20);
        return (count - 1) * Rate / (last - first);
    }

    private static double Level(float[] wave) => Math.Sqrt(wave.Average(x => (double)x * x));

    [Theory]
    [InlineData(79, 100)]
    [InlineData(104, 30)]
    [InlineData(148, 50)]
    [InlineData(186, 75)]
    [InlineData(209, 100)]
    [InlineData(275, 50)]
    [InlineData(348, 100)]
    public void DeepLowersPitchByRequestedIntervalWithoutStretching(int hz, int amount)
    {
        var shifted = Steady(hz, ToneMode.Deep, amount);
        double expected = hz * Math.Pow(2, -3d * amount / 1200);
        Assert.InRange(Frequency(shifted) / expected, .997, 1.003);
        // Compare at each input frequency, including the 72 Hz wind protection
        // shared by both paths. A fixed output floor would penalize low voices twice.
        double reference = Level(Steady(hz, ToneMode.Natural, 0));
        Assert.InRange(20 * Math.Log10(Level(shifted) / reference), -2.5, 2.5);
    }

    [Fact]
    public void WarmEmphasizesBodyRatherThanRumbleAndKeepsPitch()
    {
        double Change(double hz, int amount) => 20 * Math.Log10(Level(Steady(hz, ToneMode.Warm, amount))
            / Level(Steady(hz, ToneMode.Natural, 50)));
        Assert.InRange(Change(205, 100), 3, 4);
        Assert.InRange(Change(205, 50), 1.25, 2.25);
        Assert.True(Change(75, 100) < -2);
        Assert.InRange(Change(2600, 100), -1.5, 1);
        Assert.InRange(Frequency(Steady(176, ToneMode.Warm, 100)), 175.99, 176.01);
    }

    [Fact]
    public void NaturalAndZeroAmountHaveNoEffect()
    {
        var neutral = Steady(183, ToneMode.Natural, 0);
        foreach (var mode in Enum.GetValues<ToneMode>())
            Assert.True(neutral.AsSpan().SequenceEqual(Steady(183, mode, 0)));
        Assert.True(neutral.AsSpan().SequenceEqual(Steady(183, ToneMode.Natural, 100)));
    }

    [Fact]
    public void BypassReturnsToExactLiveBaselineAndNoOldSyllableReturns()
    {
        using var p = new VoiceProcessor(380, false, false);
        using var reference = new VoiceProcessor(380, false, false);
        Span<float> x = stackalloc float[Frame], normal = stackalloc float[Frame], y = stackalloc float[Frame];
        float previous = 0;
        for (int k = 0; k < 240; k++)
        {
            p.Tone = k switch
            {
                < 45 => new(ToneMode.Warm, 100),
                < 110 => new(ToneMode.Deep, 100),
                < 150 => new(ToneMode.Deep, 35),
                < 200 => new(ToneMode.Natural, 100),
                _ => new(ToneMode.Deep, 80)
            };
            Generate(x, k, 169, k > 163 ? 0 : .025);
            p.Process(x, y);
            reference.Process(x, normal);
            if (k is >= 155 and < 200) Assert.True(normal.SequenceEqual(y));
            if (k > 209) Assert.True(y.ToArray().Max(MathF.Abs) < .000001f);
            if (k < 163)
                foreach (float sample in y)
                {
                    Assert.True(MathF.Abs(sample - previous) < .012f, $"Click at block {k}");
                    previous = sample;
                }
        }
    }

    [Theory]
    [InlineData(ToneMode.Natural, 55)]
    [InlineData(ToneMode.Warm, 72)]
    [InlineData(ToneMode.Deep, 86)]
    public void TrialRendersExactlyTheSameSamplesAsLiveIncludingLimiter(ToneMode mode, int amount)
    {
        var tone = new VoiceTone(mode, amount);
        using var clip = new TrialClip();
        using var p = new VoiceProcessor(425, false, false) { Tone = tone };
        Span<float> x = stackalloc float[Frame], y = stackalloc float[Frame];
        for (int k = 0; k < 506; k++)
        {
            Generate(x, k, k < 170 ? 159 : 243, k % 80 < 8 ? .4 : .032);
            var meter = p.Process(x, y);
            clip.Append(x, y, meter, false, p.VoiceBeforeTone, p.ToneEngaged);
        }
        Assert.True(clip.Complete);
        using var stream = clip.OpenToneStream(425, tone);
        var result = new float[Rate * 5];
        for (int n = 0; n < result.Length;)
        {
            int count = stream.Read(result.AsSpan(n, Math.Min(347, result.Length - n)));
            Assert.True(count > 0);
            n += count;
        }
        Assert.Equal(0, stream.Read(y));
        Assert.True(clip.Processed.SequenceEqual(result));
        Assert.InRange(result.Max(MathF.Abs), .839f, VoiceProcessor.Ceiling);
        Assert.Throws<ObjectDisposedException>(() => { clip.Dispose(); clip.OpenToneStream(425, tone); });
    }

    [Fact]
    public void TrialToneCanChangeInPlaceOnOneRecording()
    {
        using var clip = new TrialClip();
        using var p = new VoiceProcessor(373, false, false);
        Span<float> x = stackalloc float[Frame], y = stackalloc float[Frame];
        for (int k = 0; k < 506; k++)
        {
            Generate(x, k, 208);
            var meter = p.Process(x, y);
            clip.Append(x, y, meter, false, p.VoiceBeforeTone, p.ToneEngaged);
        }
        using var stream = clip.OpenToneStream(373, new(ToneMode.Natural, 50));
        var second = new float[Rate];
        foreach (var mode in new[] { ToneMode.Natural, ToneMode.Deep, ToneMode.Warm, ToneMode.Deep, ToneMode.Natural })
        {
            stream.Tone = new(mode, 100);
            Assert.Equal(Rate, stream.Read(second));
            var expected = mode == ToneMode.Deep ? 208 * Math.Pow(2, -.25) : 208;
            Assert.InRange(Frequency(second.AsSpan(6000)), expected - .5, expected + .5);
        }
        Assert.Equal(0, stream.Read(second));
    }

    [Fact]
    public void RapidChangesRemainFiniteAndCannotOverrideThePeakCeiling()
    {
        using var p = new VoiceProcessor(1000, false, false);
        var rng = new Random(99313);
        var x = new float[Frame];
        var y = new float[Frame];
        for (int k = 0; k < 1300; k++)
        {
            p.Tone = new((ToneMode)rng.Next(0, 4), rng.Next(-15, 124));
            Generate(x, k, rng.Next(68, 394), k % 31 == 0 ? 20 : .2);
            x[150] = float.NaN;
            x[233] = float.PositiveInfinity;
            p.Process(x, y);
            foreach (var sample in y) Assert.True(float.IsFinite(sample) && Math.Abs(sample) <= VoiceProcessor.Ceiling);
        }
    }

    [Fact]
    public void ToneDoesNotCreateVoicesDuringPauses()
    {
        var fx = new ToneProcessor();
        var a = new float[Frame];
        var b = new float[Frame];
        for (int i = 0; i < 80; i++)
        {
            Generate(a, i, 198);
            a.CopyTo(b, 0);
            fx.Apply(a, new(ToneMode.Deep, 100), false);
            Assert.True(a.AsSpan().SequenceEqual(b));
        }
    }

    [Fact]
    public void PitchProcessingDoesNotAllocatePerBlock()
    {
        using var p = new VoiceProcessor(400, false, false) { Tone = new(ToneMode.Deep, 100) };
        var x = new float[Frame];
        var y = new float[Frame];
        Generate(x, 0, 200);
        for (int i = 0; i < 50; i++) p.Process(x, y);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) p.Process(x, y);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - start, 0, 128);
    }
}
