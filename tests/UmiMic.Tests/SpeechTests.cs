using UmiMic.Audio;
using Xunit;

namespace UmiMic.Tests;

public class SpeechTests
{
    [Fact]
    public void DistinctiveWindGustsAndKeyboardClicksDoNotOpenAContinuousChannel()
    {
        using var engine = new VoiceProcessor(400, true);
        var rng = new Random(3956);
        float[] input = new float[480], output = new float[480];
        float a = 0f, b = 0f;
        double dryEnergy = 0, wetEnergy = 0;
        int opened = 0;
        for (int block = 0; block < 500; block++)
        {
            for (int k = 0; k < 480; k++)
            {
                var t = (block * 480 + k) / 48000d;
                a += .017f * ((float)(rng.NextDouble() - .5) - a);
                b += .017f * (a - b);
                var click = block % 29 == 3 && k < 240 ? .067 * Math.Sin(k * .39) * Math.Exp(-k / 28d) : 0;
                input[k] = (float)(b * (.21 + .62 * Math.Pow(Math.Sin(3.2 * t), 4)) + .003 * Math.Sin(t * 230) + click);
            }
            engine.Process(input, output);
            if (block < 30) continue;
            if (engine.SpeechOpen) opened++;
            for (int k = 0; k < input.Length; k++)
            {
                dryEnergy += input[k] * input[k] * 16;
                wetEnergy += output[k] * output[k];
            }
        }
        Assert.True(wetEnergy < dryEnergy * .002, $"Gust suppression {10 * Math.Log10(wetEnergy / dryEnergy)} dB");
        Assert.InRange(opened, 0, 28);
    }

    [Fact]
    public void WindCutIsSelectiveAndRelaxesAfterGust()
    {
        var wind = new WindFilter();
        float[] x = new float[480], y = new float[480];
        for (int block = 0; block < 100; block++)
        {
            for (int k = 0; k < x.Length; k++) x[k] = .12f * MathF.Sin(2 * MathF.PI * 50 * (block * 480 + k) / 48000);
            wind.Process(x, y);
        }
        Assert.True(wind.Strength > .90f);
        Assert.True(y.Max(MathF.Abs) < .017);
        for (int block = 0; block < 170; block++)
        {
            for (int k = 0; k < x.Length; k++) x[k] = .12f * MathF.Sin(2 * MathF.PI * 1000 * k / 48000);
            wind.Process(x, y, 1);
        }
        Assert.True(wind.Strength < .015);
        Assert.InRange(y.Max(MathF.Abs), .118f, .121f);
    }

    [Fact]
    public void AmbientEnergyDoesNotDriveSpeechRecommendation()
    {
        var level = Enumerable.Repeat(.075f, 500).ToArray();
        var p = new float[500];
        Assert.Null(TrialClip.SuggestSpeech(level, p));
        for (int n = 120; n < 280; n++) { p[n] = .96f; level[n] = .028f; }
        Assert.Equal(400, TrialClip.SuggestSpeech(level, p));
    }

    [Fact]
    public void UnfilteredTrialIsLevelMatchedAndAlignedWithLiveOutput()
    {
        using var clip = new TrialClip();
        using var engine = new VoiceProcessor(425, false, loadModel: false);
        float[] x = new float[480], y = new float[480];
        for (int j = 0; j < 510; j++)
        {
            for (int i = 0; i < x.Length; i++) x[i] = j < 500
                ? .20f * MathF.Sin(.08f * (j * 480 + i)) * (.4f + .8f * MathF.Cos(j * .05f)) : 0;
            clip.Append(x, y, engine.Process(x, y));
        }
        Assert.True(clip.Complete);
        var compare = clip.Comparison(425);
        Assert.True(clip.Processed.SequenceEqual(compare));
        Assert.False(clip.Original.SequenceEqual(compare));
        clip.Dispose();
        Assert.True(compare.IndexOfAnyExcept(0f) < 0);
    }

    [Fact]
    public void VoiceActivityMatchesOriginalSileroModel()
    {
        float[] reference = [0.01081953f,0.01365138f,0.44859394f,0.24957886f,0.12956387f,0.08196794f,
            0.05623670f,0.04880885f,0.05172835f,0.06932069f,0.08360624f,0.05664295f,0.06327301f,
            0.05421462f,0.04248922f,0.04782654f,0.05161273f,0.10059758f,0.08986489f,0.04476283f,
            0.03432171f,0.02480923f,0.02209781f,0.02139822f];
        var vad = new SpeechDetector();
        var x = new float[512];
        for (var j = 0; j < reference.Length; j++)
        {
            for (var k = 0; k < x.Length; k++)
            {
                var i = (double)(j * 512 + k);
                double a = 2 * Math.PI * i / 16000;
                x[k] = i < 1024 || i is >= 7800 and < 9050 ? 0 :
                    (float)(.06 * Math.Sin(a * (155 + 145 * i / 16000)) + .021 * Math.Sin(a * 623) + .014 * Math.Cos(a * 967));
            }
            var value = vad.Predict16k(x);
            Assert.True(Math.Abs(value - reference[j]) < .00025f, $"Frame {j}: {value} vs reference {reference[j]}");
        }
        vad.Clear();
        Assert.Equal(0, vad.Windows);
        Assert.InRange(vad.Predict16k(new float[512]), reference[0] - .00001f, reference[0] + .00001f);
    }

    [Fact]
    public void DetectorStreamsWithoutDroppingPartialWindows()
    {
        var vad = new SpeechDetector();
        var x = new float[480];
        for (int i = 0; i < 1000; i++) vad.Push48k(x);
        Assert.Equal(312, vad.Windows);
        Assert.True(vad.Probability < .05);
    }
}
