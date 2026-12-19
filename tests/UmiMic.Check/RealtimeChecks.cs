using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using UmiMic.Audio;

namespace UmiMic.Check;

/// <summary>Real USB timing, but replace every captured sample before it enters the DSP.
/// The only signal sent to the unused virtual cable is a low-level generated tone.</summary>
internal static class RealtimeChecks
{
    public static int Run(int seconds)
    {
        using var devices = new MMDeviceEnumerator();
        var list = AudioDevices.Scan();
        if (!list.HasCable || list.CableMuted || list.Preferred(null) is not { } mic)
            throw new InvalidOperationException("Requires a physical microphone and unmuted cable");
        using var receiver = devices.GetDevice(list.CableOutputId!);
        void RequireExclusiveTest()
        {
            foreach (var endpoint in devices.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active))
            {
                using (endpoint)
                {
                    if (AudioDevices.IsCable(endpoint) && AudioDevices.HasActiveStream(endpoint, true))
                        throw new InvalidOperationException("Test stopped. The cable is being used by another program.");
                }
            }
        }
        RequireExclusiveTest();
        int t = 0;
        long firstWritten = 0, firstReceived = 0;
        IWaveIn SyntheticInput(MMDevice source)
        {
            var capture = new WasapiCapture(source, true, 30);
            // Registered before MicSession. No microphone samples survive this callback.
            capture.DataAvailable += (_, packet) =>
            {
                var samples = MemoryMarshal.Cast<byte, float>(packet.Buffer.AsSpan(0, packet.BytesRecorded));
                samples.Clear();
                var channels = capture.WaveFormat.Channels;
                for (var i = 0; i + channels <= samples.Length; i += channels)
                {
                    var value = (float)(.0030 * Math.Sin(t++ * 2 * Math.PI * 997 / 48000));
                    for (int ch = 0; ch < channels; ch++) samples[i + ch] = value;
                }
                if (samples.Length > 0) Interlocked.CompareExchange(ref firstWritten, Stopwatch.GetTimestamp(), 0);
            };
            return capture;
        }
        object sync = new();
        double total = 0;
        long count = 0;
        float max = 0;
        long stepTime = 0;
        var steps = new List<double>();
        using var reader = new WasapiCapture(receiver, true, 30) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2) };
        reader.DataAvailable += (_, packet) =>
        {
            var data = MemoryMarshal.Cast<byte, float>(packet.Buffer.AsSpan(0, packet.BytesRecorded));
            lock (sync)
            {
                float batchPeak = 0;
                for (int i = 0; i < data.Length; i += 2)
                {
                    if (firstReceived == 0 && Math.Abs(data[i]) > .0005f) firstReceived = Stopwatch.GetTimestamp();
                    total += data[i] * data[i];
                    max = Math.Max(max, Math.Abs(data[i]));
                    batchPeak = Math.Max(batchPeak, Math.Abs(data[i]));
                    count++;
                }
                if (stepTime != 0 && batchPeak > .0165f)
                {
                    steps.Add((Stopwatch.GetTimestamp() - stepTime) * 1000.0 / Stopwatch.Frequency);
                    stepTime = 0;
                }
            }
        };
        reader.StartRecording();
        try
        {
            RequireExclusiveTest();
            using var route = MicSession.Open(mic, 400, false, null, false, SyntheticInput);
            var watch = Stopwatch.StartNew();
            var nextCheck = 0L;
            var reported = 0;
            while (watch.Elapsed.TotalSeconds < seconds)
            {
                Thread.Sleep(50);
                if (watch.ElapsedMilliseconds > nextCheck)
                {
                    RequireExclusiveTest();
                    nextCheck = watch.ElapsedMilliseconds + 240;
                }
                if (route.Problem != null) throw new InvalidOperationException(route.Problem);
                if (watch.Elapsed.TotalSeconds < reported + 1) continue;
                reported++;
                double rms;
                float peak;
                long n;
                lock (sync)
                {
                    n = count;
                    peak = max;
                    rms = Math.Sqrt(total / Math.Max(1, n));
                    count = 0; total = 0; max = 0;
                }
                var expected = .003 / Math.Sqrt(2) * Boost.Factor(route.Percent);
                if (n < 22000 || Math.Abs(rms / expected - 1) > .23)
                    throw new InvalidOperationException($"Cable failed during time window {reported}: ratio={rms/expected:F3}, n={n}");
                if (reported < 4 || reported % 5 == 0 || reported == seconds)
                    Console.WriteLine($"t={reported}s  gain={route.Percent}%  rms={rms:F6}  peak={peak:F5}  expectedRatio={rms / expected:F3}  queue={route.BufferSamples / 48d:F1}ms  gaps={route.Underruns}, drops={route.Drops}");
                if (reported % 4 == 0)
                {
                    lock (sync)
                    {
                        if (route.Percent == 400) stepTime = Stopwatch.GetTimestamp();
                        route.Percent = route.Percent == 400 ? 700 : 400;
                    }
                }
            }
            var latency = (firstReceived - firstWritten) * 1000.0 / Stopwatch.Frequency;
            if (firstReceived == 0 || firstWritten == 0 || route.FrameCount < seconds * 82) throw new InvalidOperationException("No complete signal");
            Console.WriteLine($"PASS: {route.FrameCount} USB-paced blocks, {route.Underruns} underruns, {route.Drops} drops, first tone observed in about {latency:F1} ms from capture callback through CABLE Output.");
            lock (sync) if (steps.Count > 0) Console.WriteLine($"Gain changes reached cable in {steps.Average():F1}ms on average ({steps.Count} steps, min={steps.Min():F1}ms, max={steps.Max():F1}ms).");
            if (route.Underruns > 1 || route.Drops > 0) throw new InvalidOperationException("Unstable audio buffer");
        }
        finally { reader.StopRecording(); }
        return 0;
    }
}
