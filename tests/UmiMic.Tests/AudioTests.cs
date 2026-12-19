using UmiMic.Audio;
using Xunit;
using System.Runtime.InteropServices;

namespace UmiMic.Tests;

public class AudioTests
{
    private static float[] Tone(int frame, float a = .01f, float frequency = 1000)
    {
        var x = new float[480];
        for (int i = 0; i < x.Length; i++) x[i] = a * (float)Math.Sin(2 * Math.PI * frequency * (frame * x.Length + i) / 48000);
        return x;
    }

    private static double Rms(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (var s in samples) sum += s * s;
        return Math.Sqrt(sum / samples.Length);
    }

    [Theory]
    [InlineData(100, 1f)]
    [InlineData(200, 2f)]
    [InlineData(400, 4f)]
    [InlineData(673, 6.73f)]
    [InlineData(1000, 10f)]
    [InlineData(0, 1f)]
    [InlineData(2500, 10f)]
    public void PercentIsAmplitudeAcrossFullRange(int percent, float expected)
    {
        using var proc = new VoiceProcessor(percent, false);
        float[] y = new float[480], x = new float[480];
        for (int k = 0; k < 30; k++) { x = Tone(k); proc.Process(x, y); }
        Assert.InRange(Rms(y) / Rms(x), expected * .997, expected * 1.003);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NoHardClippingOrNonFiniteOutputEvenWithAbusiveInput(bool filter)
    {
        using var proc = new VoiceProcessor(1000, filter);
        Assert.True(proc.FilterAvailable);
        var random = new Random(522);
        float largest = 0;
        var y = new float[480];
        for (int k = 0; k < 160; k++)
        {
            var x = Tone(k, k % 5 == 0 ? 1 : .004f);
            if (k == 7) { x[1] = float.NaN; x[8] = float.PositiveInfinity; x[18] = float.NegativeInfinity; }
            if (k > 60) x[random.Next(480)] = -1;
            var meter = proc.Process(x, y);
            largest = Math.Max(meter.OutputPeak, largest);
            foreach (var sample in y) Assert.True(float.IsFinite(sample) && Math.Abs(sample) <= VoiceProcessor.Ceiling);
        }
        // A pure tone with clicks should not force the speech gate to open.
        // The bypass case exercises the limiter at the actual ceiling.
        if (!filter) Assert.InRange(largest, VoiceProcessor.Ceiling - .001, VoiceProcessor.Ceiling);
    }

    [Fact]
    public void SilenceRemainsSilent()
    {
        using var proc = new VoiceProcessor(1000, true);
        var x = new float[480];
        var y = new float[480];
        for (int k = 0; k < 50; k++) proc.Process(x, y);
        Assert.Equal(0, Rms(y));
    }

    [Fact]
    public void HighPassAttenuatesRumbleButRetainsSpeech()
    {
        using var proc = new VoiceProcessor(200, false);
        var dst = new float[480];
        for (int i = 0; i < 70; i++) proc.Process(Tone(i, .1f, 18), dst);
        Assert.InRange(Rms(dst), 0, .016);
        for (int i = 0; i < 70; i++) proc.Process(Tone(i, .1f, 500), dst);
        Assert.InRange(Rms(dst), .139, .143);
    }

    [Fact]
    public void LiveGainChangesSettleWithoutRestart()
    {
        using var proc = new VoiceProcessor(100, false);
        var y = new float[480];
        for (var k = 0; k < 20; k++) proc.Process(Tone(k), y);
        double reference = Rms(y);
        proc.Percent = 700;
        for (int k = 20; k < 23; k++) proc.Process(Tone(k), y);
        Assert.InRange(Rms(y) / reference, 6.99, 7.01);
        proc.Percent = 100;
        for (int k = 23; k < 26; k++) proc.Process(Tone(k), y);
        Assert.InRange(Rms(y) / reference, .99, 1.01);
    }

    [Fact]
    public void FilterSuppressesStationaryNoise()
    {
        using var proc = new VoiceProcessor(400, true);
        Assert.True(proc.FilterAvailable);
        var rand = new Random(805);
        float[] x = new float[480], y = new float[480];
        double sum = 0;
        for (var frame = 0; frame < 240; frame++)
        {
            for (int i = 0; i < x.Length; i++) x[i] = (float)((rand.NextDouble() - .5) * .016);
            proc.Process(x, y);
            if (frame >= 140) sum += Rms(y) / (4 * Rms(x));
        }
        Assert.InRange(sum / 100, 0, .018);
    }

    [Fact]
    public void KnownLatencyMatchesAudioAndTrialIsPurged()
    {
        using var engine = new VoiceProcessor(200, false);
        using var trial = new TrialClip();
        float[] x = new float[480], y = new float[480];
        int firstIndex = -1;
        for (int k = 0; k < 510; k++)
        {
            x[0] = k == 0 ? .10f : 0f;
            var meter = engine.Process(x, y);
            if (firstIndex < 0 && meter.OutputPeak > .02) firstIndex = k * 480 + Array.FindIndex(y, f => Math.Abs(f) > .02f);
            trial.Append(x, y, meter);
        }
        Assert.Equal(VoiceProcessor.LatencySamples, firstIndex);
        Assert.True(trial.Complete);
        Assert.InRange(trial.Processed[0], .19f, .21f);
        Assert.Equal(.1f, trial.Original[0]);
        Assert.Equal(1, trial.Progress);
        trial.Dispose();
        Assert.Equal(0, Rms(trial.Processed));
        Assert.Equal(0, Rms(trial.Original));
    }

    [Fact]
    public void SuggestionNeedsSignalAndDynamicRange()
    {
        Assert.Null(TrialClip.Suggest(new float[500]));
        Assert.Null(TrialClip.Suggest(Enumerable.Repeat(.01f, 500).ToArray()));
        var levels = Enumerable.Range(0, 500).Select(i => i < 200 ? .0003f : .028f).ToArray();
        Assert.Equal(400, TrialClip.Suggest(levels));
    }

    [Fact]
    public void StereoMicMixDoesNotLoseSingleSideOrAntiphase()
    {
        Assert.Equal((1f, 0f), MicSession.MixWeights([.8f, 0, .3f, 0]));
        Assert.Equal((0f, 1f), MicSession.MixWeights([0, .8f, 0, .5f]));
        Assert.Equal((1f, 0f), MicSession.MixWeights([.7f, -.7f, .5f, -.5f]));
        Assert.Equal((.5f, .5f), MicSession.MixWeights([.2f, .2f, .1f, .1f]));
    }

    [Fact]
    public void QueueIsStereoBoundedAndFlushable()
    {
        var fifo = new LiveBuffer();
        var buffer = new byte[480 * 8];
        for (int i = 0; i < 300; i++) fifo.Write(Tone(i));
        Assert.True(fifo.Dropped > 0);
        Assert.InRange(fifo.BufferedSamples, 480, 480 * 8);
        Assert.Equal(buffer.Length, fifo.Read(buffer, 0, buffer.Length));
        var samples = MemoryMarshal.Cast<byte, float>(buffer);
        Assert.True(Rms(samples) > .006);
        for (int i = 0; i < samples.Length; i += 2) Assert.Equal(samples[i], samples[i + 1]);
        fifo.Clear();
        fifo.Read(buffer, 0, buffer.Length);
        Assert.Equal(0, Rms(samples));
    }

    [Theory]
    [InlineData(80)]
    [InlineData(-120)]
    public void RingAbsorbsLongClockDrift(double ppm)
    {
        var fifo = new LiveBuffer();
        var dst = new byte[480 * 8];
        var frame = Tone(0);
        fifo.Write(frame);
        fifo.Write(frame);
        double capture = 0;
        for (int i = 0; i < 30000; i++)
        {
            capture += 1 + ppm / 1_000_000d;
            while (capture >= 1) { fifo.Write(frame); capture--; }
            fifo.Read(dst, 0, dst.Length);
        }
        Assert.Equal(0, fifo.Dropped);
        Assert.InRange(fifo.Underruns, 0, 1);
        Assert.InRange(fifo.BufferedSamples, 1, 6 * 480);
    }

    [Fact]
    public void SelectActiveUsbAndNeverSubstituteUnpluggedMic()
    {
        var a = new Microphone("a", "Headset", false, false, false, 100);
        var b = new Microphone("b", "Microphone (USB Microphone)", false, true, false, 77);
        var devices = new AudioDevices([a,b], "C1", "C2", "CABLE Output", false, true);
        Assert.Equal(b, devices.Preferred(null));
        Assert.Equal(a, devices.Preferred("a"));
        Assert.Null(devices.Preferred("gone"));
        Assert.True(AudioDevices.IsVirtual("CABLE Output (VB-Audio Virtual Cable)"));
        Assert.True(AudioDevices.IsVirtual("Microphone (Steam Streaming Microphone)"));
        Assert.False(AudioDevices.IsVirtual("Microphone (USB Microphone)"));
    }

    [Fact]
    public void ProcessingLoopDoesNotAllocateForEachFrame()
    {
        using var engine = new VoiceProcessor(500, true);
        var src = Tone(1);
        var dst = new float[480];
        for (var i = 0; i < 20; i++) engine.Process(src, dst);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++) engine.Process(src, dst);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.InRange(bytes, 0, 128);
    }
}
