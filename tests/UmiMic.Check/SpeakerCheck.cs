using System.Runtime.InteropServices;
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using UmiMic.App;
using UmiMic.Audio;

namespace UmiMic.Check;

internal static class SpeakerCheck
{
    private sealed class StereoTone : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        private long _frame;
        public int Read(byte[] buffer, int offset, int count)
        {
            var data = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, count));
            for (int i = 0; i < data.Length; i += 2)
            {
                data[i] = (float)(.004 * Math.Sin(_frame * Math.Tau * 451 / 48000));
                data[i + 1] = (float)(.002 * Math.Sin(_frame++ * Math.Tau * 819 / 48000));
            }
            return count;
        }
    }

    private static string[] Defaults() =>
        (from flow in new[] { DataFlow.Render, DataFlow.Capture }
         from role in new[] { Role.Console, Role.Multimedia, Role.Communications }
         select Read(flow, role)).ToArray();

    private static string Read(DataFlow flow, Role role)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(flow, role);
        return $"{device.ID}:{device.AudioEndpointVolume.Mute}:{device.AudioEndpointVolume.MasterVolumeLevelScalar:R}";
    }

    public static int Run()
    {
        using var endpoints = new MMDeviceEnumerator();
        var before = Defaults();
        var devices = SpeakerDevices.Scan();
        if (devices.BridgeId == null || devices.BridgeMuted) throw new InvalidOperationException("No usable Steam Streaming Speakers.");
        using var bridge = endpoints.GetDevice(devices.BridgeId);
        if (!SpeakerDevices.IsBridge(bridge) || devices.Outputs.Any(d => d.Id == bridge.ID) ||
            before.Any(v => v.StartsWith(bridge.ID + ":")) || AudioDevices.HasActiveStream(bridge, true))
            throw new InvalidOperationException("Virtual playback device busy or selected as default. Skipping.");
        Console.WriteLine($"Idle virtual stereo source: {bridge.FriendlyName}, hardware outputs excluded from test.");
        var gate = new object();
        double left = 0, right = 0;
        int frames = 0;
        void Accumulate(float[] data)
        {
            lock (gate)
            {
                for (int i = 0; i < data.Length; i += 2)
                {
                    left += data[i] * data[i];
                    right += data[i + 1] * data[i + 1];
                    frames++;
                }
            }
        }
        using (var loop = SpeakerSession.MeasureVirtual(new(100, SpeakerMode.Natural, false, 0), Accumulate))
        using (var generator = new WasapiOut(bridge, AudioClientShareMode.Shared, true, 20))
        {
            generator.Init(new StereoTone());
            if (AudioDevices.HasActiveStream(bridge, true)) throw new InvalidOperationException("Another app started playback.");
            generator.Play();
            double reference = 0;
            foreach (int gain in new[] { 100, 125, 200, 400 })
            {
                loop.Settings = new(gain, SpeakerMode.Natural, false, 0);
                Thread.Sleep(350);
                lock (gate) { frames = 0; left = right = 0; }
                Thread.Sleep(850);
                if (loop.Problem is string issue) throw new InvalidOperationException(issue);
                if (AudioDevices.HasActiveStream(bridge, true)) throw new InvalidOperationException("Virtual device is in use.");
                lock (gate)
                {
                    if (frames < 25000 || left <= 0 || right <= 0) throw new InvalidOperationException("Insufficient stereo data.");
                    double rms = Math.Sqrt(left / frames);
                    if (gain == 100) reference = rms;
                    double ratio = rms / reference, stereo = Math.Sqrt(left / right);
                    Console.WriteLine($"{gain}%: {frames} frames, amplitude x{ratio:F4}, L/R x{stereo:F4}.");
                    if (Math.Abs(stereo - 2) > .04 || Math.Abs(ratio - gain * .01) > .035)
                        throw new InvalidOperationException("Incorrect gain or stereo image.");
                }
            }
            generator.Stop();
        }
        if (!Defaults().SequenceEqual(before)) throw new InvalidOperationException("Device settings changed during test.");
        Console.WriteLine("OK  Virtual loopback only. All six Windows endpoint roles, mute and volume unchanged.");
        return 0;
    }

    // Opt-in only. Hold the processor at unity and verify restoration in finally.
    // With preview enabled this explicitly presses the quiet left/right test button.
    internal static int LiveUsb(bool preview)
    {
        var before = Defaults();
        var devices = SpeakerDevices.Scan();
        var usb = devices.Outputs.SingleOrDefault(d => d.IsDefault && !d.Muted && d.Name.Contains("USB", StringComparison.OrdinalIgnoreCase));
        if (usb == null || devices.BridgeId == null || devices.BridgeMuted || File.Exists(OutputLease.Journal) ||
            before.Any(v => v.StartsWith(devices.BridgeId + ":")) || System.Diagnostics.Process.GetProcessesByName("UmiMic").Length != 0)
            throw new InvalidOperationException("Requires idle bridge, USB default, no other Umi Mic session or recovery.");
        using var devicesApi = new MMDeviceEnumerator();
        using var bridge = devicesApi.GetDevice(devices.BridgeId);
        using var target = devicesApi.GetDevice(usb.Id);
        if (AudioDevices.HasActiveStream(bridge, true)) throw new InvalidOperationException("Bridge already in use.");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/UmiMic;component/Theme.xaml") });
        var sp = new SpeakerPanel();
        sp.Initialize(new Preferences(SpeakerPercent: 100, SpeakerId: usb.Id), false);
        var win = new Window { Content = sp, ShowInTaskbar = false, ShowActivated = false, Left = -24000, Top = -24000, Width = 484, Height = 690 };
        win.Show();
        void Click() => sp.SpeakerPower.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        void Wait(int ms)
        {
            var frame = new DispatcherFrame();
            var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            tick.Tick += (_,_) => { tick.Stop(); frame.Continue = false; };
            tick.Start();
            Dispatcher.PushFrame(frame);
        }
        try
        {
            if (sp.Settings != new SpeakerSettings(100, SpeakerMode.Natural, false, 0) || !sp.Automatic ||
                sp.SelectedDeviceId != usb.Id || !sp.SpeakerPower.IsEnabled || !before.SequenceEqual(Defaults()))
                throw new InvalidOperationException("Unexpected USB settings.");
            Console.WriteLine($"Button test: {usb.Name}, 100%, flat stereo. Left/right preview={preview}.");
            Click();
            while (sp.Busy) Wait(50);
            if (!sp.Active || WindowsOutput.CurrentId(Role.Multimedia) != devices.BridgeId)
                throw new InvalidOperationException("Playback failed: " + sp.Alert.Text);
            bool signal = false;
            float peak = 0;
            if (preview) sp.StereoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            for (int i = 0; i < 60 && sp.Active; i++)
            {
                Wait(50);
                signal |= sp.LevelLabel.Text.Contains("stereo") || sp.LevelLabel.Text.Contains("đỉnh");
                peak = Math.Max(peak, target.AudioMeterInformation.MasterPeakValue);
            }
            if (!sp.Active) throw new InvalidOperationException(sp.Alert.Text);
            Click();
            Console.WriteLine($"OK  Temporary Windows output and USB playback active. DSP signal={signal}, USB peak={peak:F6}.");
            if (sp.Active || sp.Alert.Text != "") throw new InvalidOperationException("Stop failed: " + sp.Alert.Text);
            if (preview && (!signal || peak < .0001)) throw new InvalidOperationException("Preview did not reach both meters.");
        }
        finally
        {
            while (sp.Busy) Wait(50);
            sp.Stop();
            if (File.Exists(OutputLease.Journal)) SpeakerSession.RecoverOutput();
            win.Close();
            app.Shutdown();
            if (File.Exists(OutputLease.Journal) || !before.SequenceEqual(Defaults()))
                throw new InvalidOperationException("Check Windows default roles and volume.");
            Console.WriteLine("OK  All render, mic and communications defaults, volume and mute restored. No pending recovery.");
        }
        return 0;
    }
}
