using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using UmiMic.Audio;
using Xunit;

namespace UmiMic.Tests;

public sealed class SpeakerTests
{
    private static float[] Wave(float amplitude, int frequency = 1000, float right = .5f)
    {
        var x = new float[SpeakerProcessor.Samples];
        for (int n = 0; n < x.Length; n += 2)
        {
            x[n] = (float)(amplitude * Math.Sin(Math.Tau * frequency * (n / 2) / 48000));
            x[n + 1] = x[n] * right;
        }
        return x;
    }

    private static SpeakerMeter Measure(SpeakerSettings value, float amplitude = .02f, int frequency = 1000)
    {
        var p = new SpeakerProcessor(value);
        var x = Wave(amplitude, frequency);
        var y = new float[x.Length];
        for (int k = 0; k < 180; k++) p.Process(x, y);
        return p.Process(x, y);
    }

    [Theory]
    [InlineData(100, 1)]
    [InlineData(125, 1.25)]
    [InlineData(177, 1.77)]
    [InlineData(200, 2)]
    [InlineData(400, 4)]
    [InlineData(-99, 1)]
    [InlineData(500, 4)]
    public void StereoGainIsLinearBeforeTheLimiter(int percent, double expected)
    {
        var meter = Measure(new(percent, SpeakerMode.Natural, false, 0));
        Assert.InRange(meter.Left / .02, expected - .0001, expected + .0001);
        Assert.InRange(meter.Right / .01, expected - .0001, expected + .0001);
        Assert.False(meter.Limited);
    }

    [Theory]
    [InlineData(-100, .02, 0)]
    [InlineData(-50, .02, .005)]
    [InlineData(25, .015, .01)]
    [InlineData(100, 0, .01)]
    public void BalanceOnlyAttenuatesTheOppositeChannel(int pan, double l, double r)
    {
        var v = Measure(new(100, SpeakerMode.Natural, false, pan));
        Assert.InRange(v.Left, l - .00001, l + .00001);
        Assert.InRange(v.Right, r - .00001, r + .00001);
    }

    [Fact]
    public void PresetsShapeBassAndSpeech()
    {
        var bass = new SpeakerSettings(100, SpeakerMode.Bass, false, 0);
        var speech = bass with { Mode = SpeakerMode.Dialogue };
        Assert.True(Measure(bass, .02f, 100).Left > .031);
        Assert.True(Measure(speech, .02f, 200).Left < .017);
        Assert.True(Measure(speech, .02f, 2200).Left > .028);
        Assert.InRange(Measure(bass, .02f, 3000).Left, .019f, .021f);
    }

    [Fact]
    public void LevelingLiftsQuietPassagesAndReducesLoudOnes()
    {
        var v = new SpeakerSettings(100, SpeakerMode.Natural, true, 0);
        var quiet = Measure(v, .02f);
        var loud = Measure(v, .5f);
        Assert.InRange(quiet.Left, .033f, .036f);
        Assert.InRange(loud.Left, .25f, .4f);
        Assert.InRange(loud.Left / loud.Right, 1.999f, 2.001f);
    }

    [Fact]
    public void LinkedLimiterKeepsChannelRatioAndDoesNotLeakAcrossReset()
    {
        var p = new SpeakerProcessor(new(400, SpeakerMode.Natural, false, 0));
        var x = Wave(.98f);
        var y = new float[x.Length];
        for (int k = 0; k < 25; k++) p.Process(x, y);
        var v = p.Process(x, y);
        Assert.True(v.Limited);
        Assert.InRange(v.Left, .87f, SpeakerProcessor.Ceiling);
        for (int n = 0; n < y.Length; n += 2) Assert.Equal(y[n] * .5f, y[n + 1], 6);
        p.Clear();
        Array.Clear(x);
        Assert.Equal(default, p.Process(x, y));
        Assert.All(y, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void InvalidSamplesAndFastChangesStayBounded()
    {
        var p = new SpeakerProcessor(SpeakerSettings.Default);
        var x = Wave(.99f, 100);
        var y = new float[x.Length];
        x[0] = float.NaN; x[4] = float.PositiveInfinity; x[7] = float.NegativeInfinity; x[23] = 1e10f;
        for (int n = 0; n < 80; n++)
        {
            var cfg = new SpeakerSettings(n % 2 == 0 ? 100 : 400, (SpeakerMode)(n % 3), n % 4 == 0, n * 4 - 150);
            p.Settings = cfg;
            Assert.Equal(cfg.Validated, p.Settings);
            p.Process(x, y);
            foreach (float f in y) Assert.True(float.IsFinite(f) && Math.Abs(f) <= SpeakerProcessor.Ceiling);
        }
        Assert.Throws<ArgumentException>(() => p.Process(x.AsSpan(1), y));
        Assert.Throws<ArgumentException>(() => p.Process(x, y.AsSpan(1)));
    }

    [Fact]
    public void SpeakerSettingsClampBeforePacking()
    {
        var p = new SpeakerProcessor(new(int.MaxValue, (SpeakerMode)90, true, int.MinValue));
        Assert.Equal(new SpeakerSettings(400, SpeakerMode.Natural, true, -100), p.Settings);
        p.Settings = new(122, SpeakerMode.Dialogue, false, 46);
        Assert.Equal(new SpeakerSettings(122, SpeakerMode.Dialogue, false, 46), p.Settings);
    }

    [Fact]
    public void GainChangesAreRampedAndHardPanDoesNotBleed()
    {
        var p = new SpeakerProcessor(new(100, SpeakerMode.Natural, false, 0));
        var x = Enumerable.Repeat(.04f, SpeakerProcessor.Samples).ToArray();
        var y = new float[x.Length];
        for (int k = 0; k < 30; k++) p.Process(x, y);
        p.Settings = new(400, SpeakerMode.Natural, false, 100);
        float old = y[^1];
        for (int k = 0; k < 3; k++)
        {
            p.Process(x, y);
            for (int i = 1; i < y.Length; i += 2)
            {
                Assert.InRange(Math.Abs(y[i] - old), 0, .0004f);
                old = y[i];
            }
        }
        Assert.Equal(0f, y[^2]);
        Assert.Equal(.16f, y[^1], 5);
    }

    [Fact]
    public void StereoFifoPreservesSeparationAcrossWrapsAndClockDrift()
    {
        var q = new LiveBuffer(stereo: true);
        var x = Wave(.3f, 1000, -.25f);
        var buffer = new byte[481 * 8 + 8];
        q.Write(x);
        for (int k = 0; k < 2500; k++)
        {
            q.Write(x);
            int bytes = (k % 11 == 0 ? 481 : 480) * 8;
            Assert.Equal(bytes, q.Read(buffer, 4, bytes));
            var pcm = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(4, bytes));
            for (int i = 0; i < pcm.Length; i += 2)
                if (Math.Abs(pcm[i + 1] + pcm[i] * .25f) > .000001f) Assert.Fail("Channels mixed");
        }
        Assert.Equal(0, q.Underruns);
        Assert.Equal(0, q.Dropped);
        Assert.InRange(q.BufferedSamples, 100, 2300);
        for (int n = 0; n < 35; n++) q.Write(x);
        Assert.True(q.Dropped > 0);
        Assert.InRange(q.BufferedSamples, 1, 480 * 8);
        q.Clear();
        q.Read(buffer, 0, buffer.Length);
        Assert.All(buffer, b => Assert.Equal(0, b));
        Assert.Throws<ArgumentException>(() => q.Write(new float[480]));
    }

    [Fact]
    public void PreviewIsShortQuietAndAlternatesWithoutOpeningDevices()
    {
        using var test = new StereoPreview();
        var data = new byte[48000 * 2 * 8];
        int bytes = test.Read(data, 0, data.Length);
        Assert.Equal(67200 * 8, bytes);
        Assert.Equal(0, test.Read(data, 0, 8));
        var samples = MemoryMarshal.Cast<byte, float>(data.AsSpan(0, bytes));
        float left = 0, right = 0;
        for (int i = 0; i < samples.Length; i += 2)
        {
            if (i < samples.Length / 2) Assert.Equal(0f, samples[i + 1]);
            else Assert.Equal(0f, samples[i]);
            left = Math.Max(left, Math.Abs(samples[i]));
            right = Math.Max(right, Math.Abs(samples[i + 1]));
        }
        Assert.InRange(left, .00595f, .00601f);
        Assert.InRange(right, .00595f, .00601f);
    }

    [Fact]
    public void DspUsesNoPerBlockManagedAllocation()
    {
        var p = new SpeakerProcessor(new(250, SpeakerMode.Bass, true, 22));
        var x = Wave(.3f);
        var y = new float[x.Length];
        for (int n = 0; n < 20; n++) p.Process(x, y);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int n = 0; n < 500; n++) p.Process(x, y);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }
}

public sealed class OutputLeaseTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"umi-output-{Guid.NewGuid():N}");
    private string Journal => Path.Combine(_folder, "route.json");
    private readonly FakePolicy _policy = new();
    private sealed class FakePolicy : IOutputPolicy
    {
        internal readonly Dictionary<Role, string> Defaults = new()
        {
            [Role.Console] = "usb", [Role.Multimedia] = "usb", [Role.Communications] = "headset"
        };
        internal bool BlockMedia, Unplugged;
        public string? Current(Role role) => Defaults.GetValueOrDefault(role);
        public bool IsActive(string id, bool bridge) => bridge ? id == "bridge" :
            id == "headset" || (id == "usb" && !Unplugged);
        public void Select(Role role, string id)
        {
            if (BlockMedia && role == Role.Multimedia && id == "bridge") throw new UnauthorizedAccessException();
            Assert.Contains(id, new[] { "usb", "headset", "bridge" });
            Defaults[role] = id;
        }
    }

    [Fact]
    public void OtherCallHeadsetAndExplicitUserChangesSurvive()
    {
        var lease = OutputLease.Start("bridge", Journal, _policy);
        Assert.Equal("headset", _policy.Defaults[Role.Communications]);
        Assert.Equal("bridge", _policy.Defaults[Role.Multimedia]);
        Assert.True(File.Exists(Journal));
        _policy.Defaults[Role.Multimedia] = "headset";
        Assert.True(lease.Restore());
        Assert.Equal("headset", _policy.Defaults[Role.Multimedia]);
        Assert.Equal("usb", _policy.Defaults[Role.Console]);
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public void PartialSwitchFailureRestoresEarlierRoles()
    {
        _policy.BlockMedia = true;
        Assert.Throws<InvalidOperationException>(() => OutputLease.Start("bridge", Journal, _policy));
        Assert.Equal("usb", _policy.Defaults[Role.Console]);
        Assert.Equal("usb", _policy.Defaults[Role.Multimedia]);
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public void InterruptedAppRecoversAfterSpeakerIsReconnected()
    {
        _policy.Defaults[Role.Communications] = "usb";
        _ = OutputLease.Start("bridge", Journal, _policy);
        Assert.All(_policy.Defaults.Values, x => Assert.Equal("bridge", x));
        _policy.Unplugged = true;
        Assert.False(OutputLease.Recover(Journal, _policy));
        Assert.True(File.Exists(Journal));
        _policy.Unplugged = false;
        Assert.True(OutputLease.Recover(Journal, _policy));
        Assert.All(_policy.Defaults.Values, x => Assert.Equal("usb", x));
        Assert.True(OutputLease.Recover(Journal, _policy));
        Assert.False(File.Exists(Journal));
    }

    [Fact]
    public void CableAndMicrophoneAreNeverSelectedAsTheBridge()
    {
        foreach (string invalid in new[] { "mic", "cable", "usb", "headset" })
            Assert.Throws<InvalidOperationException>(() => OutputLease.Start(invalid, Journal, _policy));
        Assert.False(File.Exists(Journal));
        _policy.Defaults[Role.Multimedia] = "cable";
        Assert.Throws<InvalidOperationException>(() => OutputLease.Start("bridge", Journal, _policy));
        Assert.Equal("cable", _policy.Defaults[Role.Multimedia]);
    }

    [Fact]
    public void CorruptJournalNeverChangesAnyRoles()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Journal, "{oops");
        Assert.False(OutputLease.Recover(Journal, _policy));
        Assert.Throws<InvalidOperationException>(() => OutputLease.Start("bridge", Journal, _policy));
        Assert.Equal("usb", _policy.Defaults[Role.Multimedia]);
    }

    public void Dispose()
    {
        if (File.Exists(Journal)) File.Delete(Journal);
        if (Directory.Exists(_folder)) Directory.Delete(_folder);
    }
}
