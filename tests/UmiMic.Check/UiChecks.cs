using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UmiMic.App;
using UmiMic.Audio;

namespace UmiMic.Check;

internal static class UiChecks
{
    private sealed class TestOutput(SpeakerSettings value) : ISpeakerSession
    {
        public SpeakerSettings Settings { get; set; } = value;
        public bool Restored { get; private set; }
        public string? Problem { get; set; }
        public bool Tested { get; private set; }
        public void TestStereo() => Tested = true;
        public SpeakerMeter ReadLevels() => new(.17f, .09f, false);
        public void Dispose() => Restored = true;
    }

    private static void Click(Button b)
    {
        if (!b.IsEnabled) throw new InvalidOperationException("Disabled button: " + b.Name);
        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    private static void Wait(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Expect(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        Console.WriteLine("OK  " + message);
    }

    private static void Snapshot(MainWindow w, string file, double scale = 1)
    {
        w.UpdateLayout();
        var img = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth * scale), (int)Math.Ceiling(w.ActualHeight * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        img.Render(w);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(img));
        using var fs = File.Create(file);
        encoder.Save(fs);
        Console.WriteLine($"Rendered {Path.GetFileName(file)} {img.PixelWidth}x{img.PixelHeight}");
    }

    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        string profile = Path.Combine(folder, "isolated-settings.json");
        File.WriteAllText(profile, """{"Percent":373,"Denoise":true,"MicId":"USB"}""");
        var legacy = Preferences.Load(profile);
        Expect(legacy.Percent == 373 && legacy.Denoise && legacy.MicId == "USB" &&
            legacy.Mode == ToneMode.Natural && legacy.Amount == 50, "1.1 profile keeps existing gain, mic and filter");
        Expect(legacy.SpeakerPercent == 125 && legacy.SpeakerMode == SpeakerMode.Natural &&
            legacy.AutoRoute && !legacy.Leveling && legacy.SpeakerId == null, "Legacy profiles get default speaker preferences");
        File.WriteAllText(profile, """{"Percent":300,"Mode":27,"Amount":240}""");
        var invalid = Preferences.Load(profile);
        Expect(invalid.Mode == ToneMode.Natural && invalid.Amount == 100, "Unknown style and excessive amount validated");
        new Preferences().Save(profile);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/UmiMic;component/Theme.xaml") });
        TrialClip? take = null;
        MicSession? active = null;
        MicSession Create(Microphone mic, int percent, bool filter, TrialClip? trial, VoiceTone tone)
        {
            if (trial != null)
            {
                // Exercise review, suggestion and cleanup using a purely generated signal.
                take = trial;
                using var processor = new VoiceProcessor(percent, false) { Tone = tone };
                float[] src = new float[480], dst = new float[480];
                for (int f = 0; f < 510; f++)
                {
                    for (int i = 0; i < src.Length; i++) src[i] = (float)((f % 100 > 20 ? .024 : .0001) * Math.Sin(.16 * i));
                    trial.Append(src, dst, processor.Process(src, dst), false, processor.VoiceBeforeTone);
                }
            }
            return active = MicSession.Open(mic, percent, filter, null, true, _ => new GeneratedCapture(), tone);
        }

        TestOutput? playing = null;
        bool disconnected = false, available = true, slow = false;
        SpeakerDevices Outputs() => new(disconnected ? [new("other", "Display Audio", false, false)] :
            [new("stereo", "Speakers (USB Audio Device)", true, false)], available ? "steam" : null, false);
        ISpeakerSession Play(SpeakerDevice d, SpeakerSettings value, bool auto)
        {
            if (d.Id != "stereo") throw new InvalidOperationException("Wrong speaker");
            if (slow) Thread.Sleep(350);
            return playing = new(value);
        }
        var w = new MainWindow(Create, profile, false, Play, Outputs)
        {
            ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -22000, Top = -22000
        };
        w.Show();
        Wait(280);
        Expect(w.Mics.SelectedItem is Microphone && w.PowerButton.IsEnabled, "Default physical mic and available virtual connection");
        Expect(w.ValueText.Text == "400" && w.StatusText.Text == "Đang tắt", "Start idle at 400%");
        Snapshot(w, Path.Combine(folder, "main.png"));
        Snapshot(w, Path.Combine(folder, "main-150.png"), 1.5);
        w.SpeakerTab.IsChecked = true;
        Wait(100);
        var sp = w.Speakers;
        Expect(sp.IsVisible && !w.MainSurface.IsVisible && sp.Settings == SpeakerSettings.Default &&
            sp.Automatic && sp.SelectedDeviceId == "stereo", "Speaker controls and default physical output");
        Snapshot(w, Path.Combine(folder, "speakers.png"));
        if (w.ActualHeight >= 740) Expect(sp.SpeakerScroll.ScrollableHeight == 0, "Speaker panel fits at normal height");
        Click(sp.More);
        Expect(sp.Settings.Percent == 135 && w.Gain.Value == 400, "Independent speaker gain");
        sp.SpeakerGain.Value = 400;
        Expect(!sp.More.IsEnabled && sp.ValueText.Text == "400", "Speaker maximum");
        sp.SpeakerGain.Value = 100;
        Expect(!sp.Less.IsEnabled, "Speaker minimum");
        sp.Pan.Value = 100;
        Click(sp.Center);
        Expect(sp.Settings.Balance == 0, "Click to center");
        sp.Bass.IsChecked = sp.Leveling.IsChecked = true;
        Click(sp.ResetSpeaker);
        Expect(sp.Settings == SpeakerSettings.Default, "Reset speaker processing only");
        disconnected = true;
        sp.Refresh();
        Expect(!sp.SpeakerPower.IsEnabled && sp.SelectedDeviceId == "stereo" && sp.Outputs.SelectedIndex == -1,
            "Never substitute another speaker for a disconnected device");
        disconnected = false;
        available = false;
        sp.Refresh();
        Expect(!sp.SpeakerPower.IsEnabled && sp.Alert.Text.Contains("Steam"), "Explain missing virtual speaker");
        available = true;
        sp.Refresh();
        Click(sp.SpeakerPower);
        for (int i = 0; i < 50 && !sp.Active; i++) Wait(40);
        Expect(sp.Active && !sp.AutoRoute.IsEnabled && !sp.Outputs.IsEnabled && w.StatusText.Text == "Đang bật loa", "Speaker only, no real device opened");
        sp.SpeakerGain.Value = 177;
        sp.Dialogue.IsChecked = sp.Leveling.IsChecked = true;
        sp.Pan.Value = -18;
        Wait(140);
        Expect(playing?.Settings == new SpeakerSettings(177, SpeakerMode.Dialogue, true, -18) &&
            sp.LevelLabel.Text.Contains("stereo"), "Speaker signal, balance, EQ and leveling update live");
        Snapshot(w, Path.Combine(folder, "speakers-live.png"));
        Click(sp.StereoButton);
        Expect(playing!.Tested && !sp.StereoButton.IsEnabled, "One deliberate stereo preview at a time");
        w.UpdateTab.IsChecked = true;
        Wait(80);
        var up = w.Updates;
        Expect(up.IsVisible && !up.Busy && up.CheckUpdate.IsEnabled && up.VersionLabel.Text.EndsWith(UpdateService.Current.ToString()),
            "Check available without interrupting audio");
        Snapshot(w, Path.Combine(folder, "updates.png"));
        up.Lookup = t => Task.Delay(20000, t).ContinueWith<UpdateNotice>(_ => throw new OperationCanceledException(t),
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        Click(up.CheckUpdate);
        Expect(up.Busy && up.CancelUpdate.IsVisible, "Check can be cancelled");
        Click(up.CancelUpdate);
        for (int i = 0; i < 50 && up.Busy; i++) Wait(20);
        Expect(!up.Busy && up.Headline.Text == "Đã huỷ", "Cancellation keeps app open");
        up.Lookup = _ => Task.FromResult(new UpdateNotice(UpdateService.Current, new("", 0, "", ""), []));
        Click(up.CheckUpdate);
        Expect(up.Headline.Text.Contains("mới nhất"), "Current release state");
        up.Lookup = _ => Task.FromResult(new UpdateNotice(new Version(9, 9, 9), new("", 3030303, "", ""), []));
        Click(up.CheckUpdate);
        Expect(up.BusyNote.IsVisible && !up.CheckUpdate.IsEnabled && sp.Active, "No installation during speaker operation");
        w.SpeakerTab.IsChecked = true;
        Click(sp.SpeakerPower);
        Expect(!sp.Active && playing?.Restored == true && up.CheckUpdate.IsEnabled,
            "Stop restores output and enables manual installation");
        sp.AutoRoute.IsChecked = false;
        Expect(sp.RouteNote.Text.Contains("bộ trộn"), "Per-app output instructions");
        w.MicTab.IsChecked = true;
        Expect(w.MainTone.NaturalTone.IsChecked == true && !w.MainTone.AmountRow.IsVisible, "New profile starts neutral");
        w.MainTone.WarmTone.IsChecked = true;
        Expect(w.MainTone.AmountRow.IsVisible && w.MainTone.AmountLabel.Text == "Độ ấm" &&
            w.MainTone.AmountValue.Text == "50%", "Warmth slider and initial amount");
        Snapshot(w, Path.Combine(folder, "warm.png"));
        w.MainTone.ToneAmount.Value = 67;
        w.MainTone.DeepTone.IsChecked = true;
        Expect(w.MainTone.Tone == new VoiceTone(ToneMode.Deep, 67), "Switching tone preserves amount");
        Snapshot(w, Path.Combine(folder, "deep.png"));
        Click(w.Plus);
        Expect(w.Gain.Value == 425, "Plus button");
        Click(w.Minus);
        Expect(w.Gain.Value == 400, "Minus button");
        w.Gain.Value = 1000;
        Expect(!w.Plus.IsEnabled && w.ValueText.Text == "1000", "Maximum");
        Snapshot(w, Path.Combine(folder, "maximum.png"));
        w.Gain.Value = 100;
        Expect(!w.Minus.IsEnabled, "Minimum");
        w.Gain.Value = 400;
        Click(w.HelpButton);
        Wait(80);
        Expect(w.GuidePage.IsVisible, "Routing instructions open");
        Snapshot(w, Path.Combine(folder, "help.png"));
        Click(w.GuideBack);
        Click(w.PowerButton);
        for (int i = 0; i < 100 && w.StatusText.Text != "Đang bật"; i++) Wait(50);
        Console.WriteLine($"UI open status={w.StatusText.Text} power={w.PowerText.Text} warning={w.Warning.Text} liveSession={active!=null} overlay={w.Overlay.Visibility} frames={active?.FrameCount}");
        Expect(w.StatusText.Text == "Đang bật" && active != null, "Click to start with generated audio only");
        Expect(active?.Tone == new VoiceTone(ToneMode.Deep, 67), "Selected deep voice passed to live processor before start");
        Expect(!up.CheckUpdate.IsEnabled, "Installation blocked while microphone is active");
        w.SpeakerTab.IsChecked = true;
        Click(sp.SpeakerPower);
        for (int i = 0; i < 50 && !sp.Active; i++) Wait(40);
        Expect(sp.Active && w.StatusText.Text == "Mic + loa" && w.MicDot.IsVisible && w.SpeakerDot.IsVisible, "Mic and speaker work independently at the same time");
        playing!.Problem = "Loa đã bị ngắt kết nối.";
        for (int i = 0; i < 50 && sp.Active; i++) Wait(40);
        Expect(!sp.Active && playing.Restored && sp.Alert.Text.Contains("ngắt") && w.MicDot.IsVisible,
            "Speaker disconnect restores route and leaves mic active");
        w.MicTab.IsChecked = true;
        w.MainTone.WarmTone.IsChecked = true;
        w.MainTone.ToneAmount.Value = 42;
        Expect(active?.Tone == new VoiceTone(ToneMode.Warm, 42) && active.Percent == 400,
            "Live voice style and amount independent of gain");
        w.Gain.Value = 613;
        Expect(active?.Percent == 613, "Changing slider updates active processor");
        w.Denoise.IsChecked = false;
        Expect(active?.Denoise == false, "Live denoise toggle");
        w.Denoise.IsChecked = true;
        Expect(active?.Denoise == true && active.FilterAvailable, "Voice focus enabled without changing devices");
        Wait(300);
        Snapshot(w, Path.Combine(folder, "live.png"));
        Expect(!w.Mics.IsEnabled && !w.TestButton.IsEnabled, "Protect from accidental source or trial switching during a call");
        Click(w.PowerButton);
        Expect(w.StatusText.Text == "Đang tắt" && w.TestButton.IsEnabled, "Click to stop");
        w.MainTone.NaturalTone.IsChecked = true;
        Click(w.TestButton);
        for (int i = 0; i < 60 && !w.PlaybackRow.IsEnabled; i++) Wait(50);
        Wait(100);
        Expect(w.TrialPage.IsVisible && w.PlaybackRow.IsEnabled && take?.Complete == true, "Private A/B review ready");
        Expect(w.UnfilteredButton.IsVisible && w.BoostedButton.Content.ToString() == "Đã lọc", "Matched gain A/B controls available");
        Snapshot(w, Path.Combine(folder, "trial.png"));
        w.ReviewTone.DeepTone.IsChecked = true;
        w.ReviewTone.ToneAmount.Value = 58;
        Expect(w.BoostedButton.Content.ToString() == "Nghe trầm" && w.TrialBack.Content.ToString() == "Dùng giọng này"
            && w.MainTone.Tone.Mode == ToneMode.Natural, "Trial previews a different style without committing");
        Snapshot(w, Path.Combine(folder, "trial-deep.png"));
        Click(w.TrialBack);
        Expect(w.MainTone.Tone == new VoiceTone(ToneMode.Deep, 58) && w.Gain.Value == 613 && !w.Overlay.IsVisible &&
            take!.Count == 0, "Use chosen tone without changing gain, clear trial");
        Click(w.TestButton);
        for (int i = 0; i < 60 && !w.PlaybackRow.IsEnabled; i++) Wait(50);
        Expect(w.ReviewTone.Tone == w.MainTone.Tone, "Next trial inherits the chosen voice");
        Expect(w.SuggestionButton.Visibility == Visibility.Visible, "Calibrated recommendation available");
        var recommendation = take!.RecommendedPercent;
        Click(w.SuggestionButton);
        Expect(w.Gain.Value == recommendation && !w.Overlay.IsVisible, "Apply recommendation and return");
        Expect(take.Count == 0 && take.Original[1] == 0 && take.Processed[20] == 0, "Trial cleared after leaving");
        w.Denoise.IsChecked = false;
        w.Gain.Value = 769;
        w.MaxHeight = 445;
        Wait(100);
        Snapshot(w, Path.Combine(folder, "compact.png"));
        Expect(w.MainScroll.ScrollableHeight > 0, "Short work area stays scrollable");
        Expect(w.PowerButton.TranslatePoint(new Point(0, w.PowerButton.ActualHeight), w).Y <= w.ActualHeight,
            "Power stays accessible even when content scrolls");
        w.SpeakerTab.IsChecked = true;
        Wait(80);
        Snapshot(w, Path.Combine(folder, "compact-speakers.png"));
        Expect(sp.SpeakerPower.TranslatePoint(new Point(0, sp.SpeakerPower.ActualHeight), w).Y <= w.ActualHeight,
            "Speaker power remains visible on a short screen");
        slow = true;
        Click(sp.SpeakerPower);
        w.Close();
        Expect(w.IsVisible, "Close waits for speaker startup");
        for (int i = 0; i < 60 && w.IsVisible; i++) Wait(40);
        Expect(!w.IsVisible && playing!.Restored && !sp.Active, "Close during startup disposes pending session");
        var saved = Preferences.Load(profile);
        Expect(saved.Percent == 769 && !saved.Denoise && saved.MicId != null, "Selected mic, filter and gain persist");
        Expect(saved.Mode == ToneMode.Deep && saved.Amount == 58, "Style and intensity persist");
        Expect(saved.SpeakerPercent == 177 && saved.SpeakerMode == SpeakerMode.Dialogue && saved.Leveling &&
            saved.Balance == -18 && !saved.AutoRoute && saved.SpeakerId == "stereo", "Speaker settings and device persist independently");
        File.WriteAllText(profile, "{invalid-json");
        Expect(Preferences.Load(profile).Percent == Boost.Default, "Corrupt settings fall back safely");
        File.Delete(profile);
        app.Shutdown();
        return 0;
    }
}
