using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using UmiMic.Audio;

namespace UmiMic.Check;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0) { Console.WriteLine("Use devices, meter, cable, speaker, speech <wav>, realtime, ui, offline, bench, verify-update <folder> or check-update <folder>."); return 0; }
            if (args is ["verify-update", var local]) return UpdateChecks.Local(local);
            if (args is ["check-update", var download]) return UpdateChecks.Published(download).GetAwaiter().GetResult();
            if (args[0] == "speaker") return SpeakerCheck.Run();
            if (args is ["speaker-usb", "--switch-for-3s-at-100"]) return SpeakerCheck.LiveUsb(false);
            if (args is ["speaker-usb", "--switch-for-3s-at-100", "--preview"]) return SpeakerCheck.LiveUsb(true);
            if (args[0] == "offline")
            {
                if (args.Length == 1) return OfflineCheck.Run();
                if (args.Length != 3 || !Enum.TryParse<ToneMode>(args[1], true, out var tone) ||
                    !Enum.IsDefined(tone) || !int.TryParse(args[2], out int amount) || amount is < 0 or > 100)
                    throw new ArgumentException("offline [natural|warm|deep 0..100]");
                return OfflineCheck.Run(new(tone, amount));
            }
            if (args[0] == "realtime") return RealtimeChecks.Run(args.Length > 1 ? Math.Clamp(int.Parse(args[1]), 3, 600) : 15);
            if (args[0] == "ui") return UiChecks.Run(args[1]);
            if (args[0] == "bench") { Benchmark(); return 0; }
            if (args[0] == "speech") { Speech(args[1]); return 0; }
            var devices = AudioDevices.Scan();
            var mic = devices.Preferred(null);
            Console.WriteLine($"Input: {mic?.Name}  •  Level {mic?.Level}%  •  Mic muted: {mic?.Muted}");
            Console.WriteLine($"Cable: {devices.CableName}, paired={devices.HasCable}, default communication={devices.CableIsDefault}, muted={devices.CableMuted}");
            switch (args[0])
            {
                case "devices": return 0;
                case "meter":
                    if (mic == null) throw new InvalidOperationException("No physical mic");
                    using (var session = MicSession.MeasureOnly(mic, 400, false))
                    {
                        Thread.Sleep(1600);
                        if (session.Problem != null || session.FrameCount < 75) throw new InvalidOperationException(session.Problem ?? "No capture events");
                        var m = session.ReadMeters();
                        Console.WriteLine($"Capture and DSP only, no routing or recording: {session.FrameCount} frames. Signal present={m.Input > .00001}, output present={m.Output > .00001}. Filter loaded={session.FilterAvailable}");
                    }
                    return 0;
                case "cable":
                    VerifyCable(devices); return 0;
                default: throw new ArgumentException("Unknown check");
            }
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void VerifyCable(AudioDevices list)
    {
        if (!list.HasCable || list.CableMuted) throw new InvalidOperationException("VB-CABLE is unavailable or muted.");
        using var enumerator = new MMDeviceEnumerator();
        using var render = enumerator.GetDevice(list.CableInputId!);
        using var receiver = enumerator.GetDevice(list.CableOutputId!);
        if (render.DataFlow != DataFlow.Render || !AudioDevices.IsCable(render) || !AudioDevices.IsCable(receiver))
            throw new InvalidOperationException("Not a virtual cable");
        void CheckIdle()
        {
            foreach (var d in enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active))
            {
                using (d) if (AudioDevices.IsCable(d) && AudioDevices.HasActiveStream(d, true))
                    throw new InvalidOperationException("Skipped. Another app is using the cable.");
            }
        }
        CheckIdle();
        using var capture = new WasapiCapture(receiver, true, 30) { WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2) };
        using var sink = new WasapiOut(render, AudioClientShareMode.Shared, true, 20);
        using var tone = new TestTone();
        var gate = new object();
        double power = 0;
        long samples = 0;
        long crossings = 0, first = 0, last = 0;
        float previous = 0;
        Exception? failure = null;
        capture.DataAvailable += (_, data) =>
        {
            var s = MemoryMarshal.Cast<byte, float>(data.Buffer.AsSpan(0, data.BytesRecorded));
            lock (gate)
            {
                for (int i = 0; i < s.Length; i += 2)
                {
                    power += s[i] * s[i];
                    if (s[i] >= 0 && previous < 0)
                    {
                        if (crossings++ == 0) first = samples;
                        last = samples;
                    }
                    previous = s[i];
                    samples++;
                }
            }
        };
        capture.RecordingStopped += (_, st) => { if (st.Exception != null) failure = st.Exception; };
        sink.PlaybackStopped += (_, st) => { if (st.Exception != null) failure = st.Exception; };
        sink.Init(tone);
        capture.StartRecording();
        try
        {
            CheckIdle();
            sink.Play();
            double baseline = 0;
            foreach (var level in new[] { 100, 400, 1000, 200 })
            {
                tone.Percent = level;
                for (int j = 0; j < 4; j++) { Thread.Sleep(80); CheckIdle(); }
                lock (gate) { power = 0; samples = 0; }
                for (int j = 0; j < 5; j++) { Thread.Sleep(70); CheckIdle(); }
                double rms;
                long n;
                lock (gate) { rms = Math.Sqrt(power / Math.Max(1, samples)); n = samples; }
                if (failure != null) throw failure;
                if (rms < .0001 || n < 5000) throw new InvalidOperationException($"No cable signal ({n} samples, RMS {rms})");
                if (level == 100) baseline = rms;
                var ratio = rms / baseline;
                Console.WriteLine($"VB-CABLE receiver {level,4}%  RMS {rms:F7}  ratio {ratio:F4}x  ({n} samples)");
                if (Math.Abs(ratio / Boost.Factor(level) - 1) > .05) throw new InvalidOperationException("Gain deviates by >5%");
            }
            // A known periodic test signal with noise reduction off lets us measure
            // the actual pitch and EQ received by a calling app, without using a mic.
            tone.Percent = 373;
            tone.Frequency = 200;
            baseline = 0;
            foreach (var mode in new VoiceTone[] { new(ToneMode.Natural, 50), new(ToneMode.Warm, 100),
                new(ToneMode.Deep, 50), new(ToneMode.Deep, 100), new(ToneMode.Natural, 50) })
            {
                tone.Tone = mode;
                for (int k = 0; k < 5; k++) { Thread.Sleep(65); CheckIdle(); }
                lock (gate) { samples = crossings = first = last = 0; power = 0; previous = 0; }
                for (int k = 0; k < 11; k++) { Thread.Sleep(65); CheckIdle(); }
                double rms, hz;
                lock (gate)
                {
                    if (samples < 20000 || crossings < 70 || last == first) throw new InvalidOperationException("Incomplete tone capture");
                    hz = VoiceProcessor.Rate * (crossings - 1d) / (last - first);
                    rms = Math.Sqrt(power / samples);
                }
                if (failure != null) throw failure;
                double target = 200 * Math.Pow(2, mode.Semitones / 12d);
                if (mode.Mode == ToneMode.Natural && baseline == 0) baseline = rms;
                double change = 20 * Math.Log10(rms / baseline);
                Console.WriteLine($"CABLE Output at 373% {mode.Mode} {mode.Amount}%: {hz:F2} Hz, target {target:F2} Hz, level {change:F2} dB vs natural");
                if (Math.Abs(hz - target) > 1.5 || !double.IsFinite(change) ||
                    (mode.Mode == ToneMode.Warm && change is < 2.5 or > 4) ||
                    (mode.Mode == ToneMode.Natural && Math.Abs(change) > .25))
                    throw new InvalidOperationException("Tone did not reach VB-CABLE as expected");
            }
        }
        finally { sink.Stop(); capture.StopRecording(); }
        Console.WriteLine("PASS: live gain, warmth, pitch and return to natural reached CABLE Output. Test signal only.");
    }

    private sealed class TestTone : IWaveProvider, IDisposable
    {
        private readonly VoiceProcessor _engine = new(100, false);
        private readonly LiveBuffer _queue = new();
        private readonly float[] _src = new float[480], _dst = new float[480];
        private int _n;
        private volatile int _frequency = 997;
        public int Frequency { set => _frequency = value; }
        public VoiceTone Tone { set => _engine.Tone = value; }
        public WaveFormat WaveFormat => _queue.WaveFormat;
        public int Percent { set => _engine.Percent = value; }
        public int Read(byte[] buffer, int offset, int count)
        {
            while (_queue.BufferedSamples < count / 8 + 600)
            {
                for (int i = 0; i < 480; i++) _src[i] = (float)(.003 * Math.Sin(_n++ * 2 * Math.PI * _frequency / 48000));
                _engine.Process(_src, _dst);
                _queue.Write(_dst);
            }
            return _queue.Read(buffer, offset, count);
        }
        public void Dispose() => _engine.Dispose();
    }

    private static void Benchmark()
    {
        foreach (bool filter in new[] { false, true })
        foreach (ToneMode mode in Enum.GetValues<ToneMode>())
        {
            using var proc = new VoiceProcessor(400, filter) { Tone = new(mode, 100) };
            float[] x = new float[480], y = new float[480];
            for (int i = 0; i < 480; i++) x[i] = (float)(.01 * Math.Cos(i * Math.Tau / 240) + .002 * Math.Sin(i * Math.Tau / 60));
            for (int i = 0; i < 60; i++) proc.Process(x, y);
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < 3000; i++) proc.Process(x, y);
            timer.Stop();
            Console.WriteLine($"Mode={mode}, filter={filter}, model={proc.FilterAvailable}. Processed 30s in {timer.Elapsed.TotalMilliseconds:F1}ms ({timer.Elapsed.TotalMilliseconds / 300:F2}% of one core, wall time).");
        }
    }

    private static void Speech(string file)
    {
        using var reader = new WaveFileReader(file);
        if (reader.WaveFormat.SampleRate != 48000 || reader.WaveFormat.BitsPerSample != 16 || reader.WaveFormat.Channels != 1) throw new ArgumentException("Expected 48k mono PCM16 WAV");
        var bytes = new byte[reader.Length];
        reader.ReadExactly(bytes,0,bytes.Length);
        var pcm = MemoryMarshal.Cast<byte, short>(bytes).ToArray();
        double refRms = Math.Sqrt(pcm.Average(s => (double)s*s));
        foreach (var level in new[] { -52, -42, -35, -28 })
        foreach (bool filter in new[] { false, true })
        {
            using var proc = new VoiceProcessor(400, filter);
            double inPower = 0, outPower = 0;
            float[] x = new float[480], y = new float[480];
            float peak = 0;
            for (int offset = 0; offset < pcm.Length + 1440; offset += 480)
            {
                for (int k = 0; k < 480; k++)
                {
                    x[k] = offset + k < pcm.Length ? (float)(pcm[offset+k] / refRms * Math.Pow(10,level/20d)) : 0;
                    inPower += x[k] * x[k];
                }
                var meters = proc.Process(x, y);
                peak = Math.Max(meters.OutputPeak, peak);
                foreach (float sample in y) outPower += sample * sample;
            }
            Console.WriteLine($"Speech {level} dBFS (400%, noise={filter}): {Math.Sqrt(outPower/inPower):F3}x, peak {Boost.Db(peak):F2} dBFS");
            if (peak > VoiceProcessor.Ceiling + .0001 || outPower < 2 * inPower) throw new InvalidOperationException("Speech gain was insufficient or clipped");
        }
    }
}
