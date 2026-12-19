using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using UmiMic.Audio;

namespace UmiMic.App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly DispatcherTimer _persist = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly Func<Microphone,int,bool,TrialClip?,VoiceTone,MicSession> _open;
    private readonly string? _profile;
    private readonly bool _showTray;
    private TrayController? _tray;
    private AudioDevices? _devices;
    private Preferences _settings;
    private MicSession? _session;
    private TrialClip? _trial;
    private TrialPlayer? _player;
    private bool _ready, _refreshing, _closing, _busy, _trialFiltered, _closePending;
    private Button? _listening;
    private int _operation;
    private float _level;
    private long _lastLimit, _lastVoice, _startTick;
    private int _trialPercent;
    private long _nextCableCheck;
    private bool _checkingCable;
    private bool Live => _session != null && _trial == null;
    private bool IsOverlay => Overlay.Visibility == Visibility.Visible;
    private int Percent => (int)Math.Round(Gain.Value);
    private Microphone? SourceMic => Mics.SelectedItem as Microphone;

    public MainWindow() : this(MicSession.Start, null, true) { }

    internal MainWindow(Func<Microphone,int,bool,TrialClip?,VoiceTone,MicSession> open, string? profile, bool showTray,
        Func<SpeakerDevice, SpeakerSettings, bool, ISpeakerSession>? speakerStart = null, Func<SpeakerDevices>? speakerScan = null)
    {
        _showTray = showTray;
        _open = open;
        _profile = profile;
        _settings = Preferences.Load(profile);
        InitializeComponent();
        MaxHeight = Math.Max(350, SystemParameters.WorkArea.Height - 18);
        Width = Math.Min(Width, Math.Max(350, SystemParameters.WorkArea.Width - 12));
        Gain.Value = _settings.Percent;
        Denoise.IsChecked = _settings.Denoise;
        MainTone.Tone = new(_settings.Mode, _settings.Amount);
        LegalTitle.Text = $"Umi Mic {UpdateService.Current}";
        Speakers.Initialize(_settings, profile == null && showTray, speakerStart, speakerScan);
        Speakers.Changed += () => { ScheduleSave(); UpdateTray(); };
        Speakers.StateChanged += SessionChanged;
        Speakers.Failed += () =>
        {
            if (_closing || _closePending || IsOverlay) return;
            SpeakerTab.IsChecked = true;
            if (!IsVisible) BringBack();
        };
        Updates.StateChanged += SessionChanged;
        Updates.Restart += Close;
        Closing += OnClosing;
        _timer.Tick += Pump;
        _persist.Tick += (_,_) => SaveSettings();
        _ready = true;
        ReloadDevices();
        ApplyGain();
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_showTray && _tray == null)
        {
            try { _tray = new(BringBack, Toggle, ToggleSpeaker, Close); }
            catch (Exception ex) when (ex is IOException or ArgumentException or System.ComponentModel.Win32Exception)
            { /* A shell without a notification area can still use normal taskbar minimization. */ }
        }
        SyncState();
        if (SourceMic is { } selected && !string.Equals(_settings.MicId, selected.Id, StringComparison.OrdinalIgnoreCase)) ScheduleSave();
    }

    private Brush ColorOf(string name) => (Brush)FindResource(name);

    private void ReloadDevices()
    {
        if (_busy || _session != null) return;
        _refreshing = true;
        var wantId = SourceMic?.Id ?? _settings.MicId;
        try
        {
            var found = AudioDevices.Scan();
            _devices = found;
            if (Mics.ItemsSource == null || !found.Microphones.Select(m => m.Id + m.Name).SequenceEqual(
                Mics.Items.Cast<Microphone>().Select(m => m.Id + m.Name)))
            {
                Mics.ItemsSource = found.Microphones;
                Mics.SelectedItem = found.Preferred(wantId);
            }
            else if (SourceMic == null && found.Preferred(wantId) is { } preferred)
                Mics.SelectedItem = Mics.Items.Cast<Microphone>().FirstOrDefault(x => x.Id == preferred.Id);
            GuideCable.Text = found.CableName ?? "Chưa có VB-CABLE";
            RouteText.Text = found.HasCable ? "Trong ứng dụng gọi, chọn mic " : "Chưa có VB-CABLE. ";
            RouteName.Text = found.HasCable ? ShortName(found.CableName!) : "Xem cách cài";
            SoundButton.Content = found.HasCable ? "Mở cài đặt âm thanh" : "Tải VB-CABLE từ hãng";
            ValidateRoute();
        }
        catch (Exception ex)
        {
            _devices = null;
            Warn(MicSession.Describe(ex));
        }
        finally
        {
            _refreshing = false;
            SyncState();
        }
    }

    private static string ShortName(string name)
    {
        var p = name.IndexOf(" (", StringComparison.Ordinal);
        return p > 0 ? name[..p] : name;
    }

    private void ValidateRoute()
    {
        if (_devices == null) return;
        var current = _devices.Microphones.FirstOrDefault(x => x.Id == SourceMic?.Id);
        if (_devices.Microphones.Count == 0) Warn("Chưa thấy mic thật. Cắm mic rồi mở danh sách để tìm lại.");
        else if (current == null) Warn("Mic đã chọn không còn kết nối. Hãy chọn lại mic ở trên.");
        else if (current.Muted) Warn("Mic này đang tắt tiếng trong Windows. Hãy bật tiếng rồi thử lại.");
        else if (!_devices.HasCable) Warn("Cần VB-CABLE để gửi giọng đã tăng vào cuộc gọi. Bạn vẫn có thể thử giọng.");
        else if (_devices.CableMuted) Warn("CABLE đang tắt tiếng. Hãy bật tiếng trong cài đặt âm thanh Windows.");
        else Warn(null);
    }

    private void Warn(string? message)
    {
        Warning.Text = message ?? "";
        Warning.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ScheduleSave()
    {
        if (!_ready || _refreshing || _closing) return;
        var tone = MainTone.Tone;
        var speaker = Speakers.Settings;
        _settings = new(Percent, Denoise.IsChecked == true, SourceMic?.Id ?? _settings.MicId, tone.Mode, tone.Amount,
            speaker.Percent, speaker.Mode, speaker.Leveling, speaker.Balance, Speakers.SelectedDeviceId, Speakers.Automatic);
        _persist.Stop();
        _persist.Start();
    }

    private void SaveSettings()
    {
        _persist.Stop();
        if (!_settings.Save(_profile) && !_closing) Warn("Không lưu được mức âm lượng. Bạn vẫn dùng được trong lần mở này.");
    }

    private void ApplyGain()
    {
        var percent = Percent;
        ValueText.Text = percent.ToString();
        Minus.IsEnabled = percent > Boost.Min;
        Plus.IsEnabled = percent < Boost.Max;
        AutomationProperties.SetHelpText(Gain, $"{percent}%");
        if (_session != null && _trial == null) _session.Percent = percent;
        UpdateTray();
    }

    private void GainChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (!_ready) return;
        ApplyGain();
        ScheduleSave();
    }

    private void MainToneChanged(object? sender, EventArgs args)
    {
        if (!_ready) return;
        if (_session != null && _trial == null) _session.Tone = MainTone.Tone;
        ScheduleSave();
    }

    private void StepClick(object sender, RoutedEventArgs args) => Gain.Value = Boost.Clamp(Percent + int.Parse((string)((Button)sender).Tag));
    private void PresetClick(object sender, RoutedEventArgs args) => Gain.Value = int.Parse((string)((Button)sender).Tag);
    private void FilterChanged(object sender, RoutedEventArgs args)
    {
        if (!_ready) return;
        if (_session != null && _trial == null)
        {
            _session.Denoise = Denoise.IsChecked == true;
            if (_session.Denoise && !_session.FilterAvailable) Warn("Không nạp được bộ lọc ồn. Tăng âm vẫn hoạt động.");
            else Warn(null);
        }
        ScheduleSave();
    }

    private void MicsDropDown(object? sender, EventArgs args) => ReloadDevices();
    private void MicChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_ready || _refreshing) return;
        ValidateRoute();
        SyncState();
        ScheduleSave();
    }

    private void SetStatus(string text, bool active)
    {
        StatusText.Text = text;
        StatusBadge.Background = ColorOf(active ? "ActiveSurface" : "Surface");
        StatusLight.Fill = ColorOf(active ? "Accent" : "Off");
        StatusText.Foreground = ColorOf(active ? "Accent" : "Muted");
    }

    private void TabChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        MainSurface.Visibility = MicTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Speakers.Visibility = SpeakerTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Updates.Visibility = UpdateTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (SpeakerTab.IsChecked == true) Speakers.Refresh();
        SyncState();
    }

    private void SessionChanged()
    {
        if (_closing) return;
        SyncState();
        if (_closePending && !Speakers.Busy && !Updates.Busy)
        {
            _closePending = false;
            Dispatcher.BeginInvoke(Close);
        }
    }

    private void SyncState()
    {
        if (!_ready) return;
        var live = Live;
        var inTrial = _trial != null;
        var state = _busy ? "Đang mở" : live ? "Đang bật" : inTrial ? (_session == null ? "Nghe thử" : "Đang thử") : "Đang tắt";
        if (Speakers.Busy) state = "Đang mở loa";
        else if (Speakers.Active && !inTrial && !_busy) state = live ? "Mic + loa" : "Đang bật loa";
        else if (live && MicTab.IsChecked != true) state = "Đang bật mic";
        SetStatus(state, live || _session != null || Speakers.Active);
        MicDot.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        SpeakerDot.Visibility = Speakers.Active ? Visibility.Visible : Visibility.Collapsed;
        Updates.SetAudio(live || _busy || inTrial || Speakers.Active || Speakers.Busy);
        Speakers.Block(Updates.Installing || inTrial);
        MicTab.IsEnabled = SpeakerTab.IsEnabled = !Updates.Installing;
        Mics.IsEnabled = !live && !_busy;
        Mics.ToolTip = live ? "Tắt tăng mic để đổi đầu vào" : "Chọn mic thật bạn đang nói vào";
        PowerText.Text = _busy ? "Đang mở mic…" : live ? "Tắt tăng mic" : "Bật tăng mic";
        AutomationProperties.SetName(PowerButton, PowerText.Text);
        PowerButton.Background = ColorOf(live ? "Stop" : "Accent");
        PowerButton.Foreground = ColorOf(live ? "Canvas" : "OnAccent");
        PowerButton.IsEnabled = !Updates.Installing && !_busy && !inTrial && (live || (SourceMic != null && _devices?.HasCable == true));
        TestButton.IsEnabled = !Updates.Installing && !_busy && !inTrial && !live && !Speakers.Busy && SourceMic != null;
        TestButton.ToolTip = live ? "Tắt tăng mic để nghe thử riêng" : "Thu 5 giây và nghe lại trong ứng dụng";
        HelpButton.IsEnabled = !inTrial && !_busy && !Updates.Installing;
        Workspace.IsEnabled = !IsOverlay;
        if (!live)
        {
            if (_devices?.HasCable == true) RouteText.Text = "Trong ứng dụng gọi, chọn mic ";
            MainMeter.SetAmplitude(0);
            LevelText.Text = _busy ? "Đang kết nối…" : "Chưa bật mic";
            LevelText.Foreground = ColorOf("Muted");
        }
        UpdateTray();
    }

    private void UpdateTray() => _tray?.Update(Live, Percent, !IsOverlay && PowerButton.IsEnabled,
        Speakers.Active, Speakers.Settings.Percent, !IsOverlay && Speakers.SpeakerPower.IsEnabled);

    private void ToggleSpeaker()
    {
        if (IsOverlay || _closing || _closePending || Updates.Installing) return;
        Speakers.Toggle();
    }

    private void ToggleClick(object sender, RoutedEventArgs args) => Toggle();

    private void Toggle()
    {
        if (_busy || _closing || _closePending || Updates.Installing || _trial != null) return;
        if (IsOverlay && Live) ShowPage(null);
        if (IsOverlay) return;
        if (Live)
        {
            StopAudio();
            Warn(null);
            SyncState();
        }
        else
        {
            ReloadDevices();
            if (_devices?.HasCable != true || SourceMic == null) return;
            _ = BeginAudio(false);
        }
    }

    private async Task BeginAudio(bool trial)
    {
        if (_busy || _closing || _closePending || Updates.Installing || SourceMic is not { } mic) return;
        int token = ++_operation;
        _busy = true;
        Warn(null);
        int percent = Percent;
        bool filter = Denoise.IsChecked == true;
        var tone = MainTone.Tone;
        var clip = trial ? new TrialClip() : null;
        _trial = clip;
        if (trial) PrepareTrial(mic, percent);
        SyncState();
        try
        {
            var opened = await Task.Run(() => _open(mic, percent, filter, clip, tone));
            if (_closing || token != _operation)
            {
                opened.Dispose();
                clip?.Dispose();
                return;
            }
            _session = opened;
            _session.Percent = Percent;
            _session.Denoise = Denoise.IsChecked == true;
            _session.Tone = MainTone.Tone;
            _level = 0;
            _lastVoice = _lastLimit = 0;
            _startTick = Environment.TickCount64;
            _nextCableCheck = _startTick + 200;
            if (trial)
            {
                _trialFiltered = filter && opened.FilterAvailable;
                SetPlaybackLabels();
                TrialState.Text = "Đang thu thử";
                TrialMessage.Text = "Bạn cứ nói với âm lượng bình thường.";
                TrialBack.Content = "Huỷ";
                TrialBack.IsEnabled = true;
            }
            else if (Denoise.IsChecked == true && !opened.FilterAvailable) Warn("Không nạp được bộ lọc ồn. Tăng âm vẫn hoạt động.");
            _timer.Start();
            ScheduleSave();
        }
        catch (Exception ex)
        {
            if (_closing || token != _operation) { clip?.Dispose(); return; }
            ShowError(MicSession.Describe(ex));
        }
        finally
        {
            if (token == _operation)
            {
                _busy = false;
                if (trial && WindowState == WindowState.Minimized) Back();
                SyncState();
            }
        }
    }

    private void ShowError(string message)
    {
        StopAudio();
        if (_trial != null)
        {
            TrialState.Text = "Chưa thu được";
            TrialMessage.Text = message;
            TrialBack.IsEnabled = RetryButton.IsEnabled = true;
            TrialBack.Content = "Quay lại";
            PlaybackRow.IsEnabled = false;
        }
        else
        {
            Warn(message);
            if (!IsVisible) BringBack();
        }
        SyncState();
    }

    private void StopAudio()
    {
        _timer.Stop();
        StopPlayer();
        var session = _session;
        _session = null;
        session?.Dispose();
        _level = 0;
    }

    private void Pump(object? sender, EventArgs args)
    {
        if (_closing) return;
        if (_player is { Done: true } p)
        {
            var error = p.Error;
            StopPlayer();
            if (error != null) TrialMessage.Text = MicSession.Describe(error);
            return;
        }
        if (_session is not { } s) return;
        if (s.Problem is { } errorText) { ShowError(errorText); return; }
        long now = Environment.TickCount64;
        var meters = s.ReadMeters();
        _level = Math.Max(meters.Output, _level * .76f);
        if (meters.Limited) _lastLimit = now;
        if (meters.Input > .00015f) _lastVoice = now;
        if (_trial != null)
        {
            TrialMeter.SetAmplitude(_level);
            TrialProgress.Value = _trial.Progress;
            TrialTime.Text = $"{Math.Ceiling((1 - _trial.Progress) * TrialClip.Seconds):0} giây";
            if (_trial.Complete) FinishTrial();
            else if (now - _startTick > 9000) ShowError("Mic gửi quá ít âm thanh. Hãy thử lại hoặc chọn mic khác.");
            return;
        }
        if (WindowState == WindowState.Minimized || !IsVisible) return;
        if (now > _nextCableCheck && !_checkingCable)
        {
            _nextCableCheck = now + 2000;
            _ = UpdateCableStatus(s);
        }
        MainMeter.SetAmplitude(_level);
        string label, color;
        if (_lastLimit > 0 && now - _lastLimit < 700) { label = "Âm lớn · Đã hạ đỉnh"; color = "Warn"; }
        else if (now - _startTick > 4000 && (_lastVoice == 0 || now - _lastVoice > 4000)) { label = "Kiểm tra mic đầu vào"; color = "Warn"; }
        else if (s.Denoise && s.FilterAvailable && !meters.Speech) { label = "Đang lọc tiếng nền"; color = "Muted"; }
        else if (_level < .006f) { label = "Đang chờ bạn nói"; color = "Muted"; }
        else if (_level < .045f) { label = "Hơi nhỏ"; color = "Muted"; }
        else if (_level > .65f) { label = "Âm lớn"; color = "Warn"; }
        else { label = "Âm vừa"; color = "Accent"; }
        if (LevelText.Text != label) { LevelText.Text = label; LevelText.Foreground = ColorOf(color); }
    }

    private async Task UpdateCableStatus(MicSession source)
    {
        _checkingCable = true;
        var id = _devices?.CableOutputId;
        try
        {
            var inUse = await Task.Run(() => AudioDevices.IsCableInUse(id));
            if (_closing || _session != source || !Live) return;
            RouteText.Text = inUse == true ? "Đã có ứng dụng dùng mic " : "Trong ứng dụng gọi, chọn mic ";
        }
        finally { _checkingCable = false; }
    }
}
