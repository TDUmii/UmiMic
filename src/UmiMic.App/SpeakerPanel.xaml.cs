using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using UmiMic.Audio;

namespace UmiMic.App;

public partial class SpeakerPanel : UserControl
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(65) };
    private Func<SpeakerDevice, SpeakerSettings, bool, ISpeakerSession> _open = SpeakerSession.Start;
    private Func<SpeakerDevices> _scan = SpeakerDevices.Scan;
    private SpeakerDevices? _devices;
    private ISpeakerSession? _session;
    private bool _ready, _refreshing, _blocked;
    private string? _savedId;
    private float _left, _right;
    private long _limit, _signal, _previewUntil, _started;
    internal event Action? Changed, StateChanged, Failed;
    internal bool Active => _session != null;
    internal bool Busy { get; private set; }
    internal bool Automatic => AutoRoute.IsChecked == true;
    internal string? SelectedDeviceId => (Outputs.SelectedItem as SpeakerDevice)?.Id ?? _savedId;
    internal SpeakerSettings Settings => new((int)Math.Round(SpeakerGain.Value),
        Dialogue.IsChecked == true ? SpeakerMode.Dialogue : Bass.IsChecked == true ? SpeakerMode.Bass : SpeakerMode.Natural,
        Leveling.IsChecked == true, (int)Math.Round(Pan.Value));

    public SpeakerPanel()
    {
        InitializeComponent();
        _timer.Tick += Pump;
        IsVisibleChanged += (_,_) => _timer.Interval = TimeSpan.FromMilliseconds(IsVisible ? 65 : 350);
    }

    internal void Initialize(Preferences p, bool recover,
        Func<SpeakerDevice, SpeakerSettings, bool, ISpeakerSession>? start = null, Func<SpeakerDevices>? scan = null)
    {
        if (start != null) _open = start;
        if (scan != null) _scan = scan;
        _savedId = p.SpeakerId;
        AutoRoute.IsChecked = p.AutoRoute;
        SetControls(new(p.SpeakerPercent, p.SpeakerMode, p.Leveling, p.Balance));
        _ready = true;
        bool ok = !recover || SpeakerSession.RecoverOutput();
        Refresh();
        Apply();
        if (!ok) Warn("Chưa trả được loa cũ. Hãy chọn loa thật trong cài đặt âm thanh Windows.");
    }

    private void SetControls(SpeakerSettings value)
    {
        _refreshing = true;
        SpeakerGain.Value = value.Percent;
        Pan.Value = value.Balance;
        Leveling.IsChecked = value.Leveling;
        (value.Mode == SpeakerMode.Dialogue ? Dialogue : value.Mode == SpeakerMode.Bass ? Bass : Neutral).IsChecked = true;
        _refreshing = false;
    }

    internal void Refresh()
    {
        if (!_ready || Busy || Active) return;
        _refreshing = true;
        try
        {
            var wanted = SelectedDeviceId;
            _devices = _scan();
            if (Outputs.ItemsSource == null || !Outputs.Items.Cast<SpeakerDevice>().SequenceEqual(_devices.Outputs))
                Outputs.ItemsSource = _devices.Outputs;
            Outputs.SelectedItem = _devices.Preferred(wanted);
            _savedId = SelectedDeviceId ?? wanted;
            Validate();
        }
        catch
        {
            _devices = null;
            Outputs.ItemsSource = null;
            Warn("Không đọc được danh sách loa. Mở danh sách để thử lại.");
        }
        finally
        {
            _refreshing = false;
            Sync();
        }
    }

    private void Validate()
    {
        if (_devices == null) return;
        Warn(_devices.BridgeId == null ? "Chưa có Steam Streaming Speakers. Nhấn ? để xem cách kết nối."
            : _devices.BridgeMuted ? "Steam Streaming Speakers đang tắt tiếng trong Windows."
            : Outputs.SelectedItem == null ? "Loa chưa kết nối. Chọn loa hoặc tai nghe thật ở trên."
            : Outputs.SelectedItem is SpeakerDevice { Muted: true } ? "Loa đang tắt tiếng trong Windows."
            : null);
    }

    private void Warn(string? message)
    {
        Alert.Text = message ?? "";
        Alert.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        if (message != null && IsVisible) Dispatcher.BeginInvoke(() => Alert.BringIntoView());
    }

    private void Apply()
    {
        var current = Settings;
        ValueText.Text = current.Percent.ToString();
        Less.IsEnabled = current.Percent > SpeakerSettings.Min;
        More.IsEnabled = current.Percent < SpeakerSettings.Max;
        Center.Content = current.Balance == 0 ? "Giữa" : $"{(current.Balance < 0 ? "Trái" : "Phải")} {Math.Abs(current.Balance)}";
        AutomationProperties.SetHelpText(Pan, Center.Content.ToString());
        AutomationProperties.SetHelpText(SpeakerGain, $"{current.Percent}%");
        if (_session != null) _session.Settings = current;
        RouteNote.Text = Automatic
            ? "Windows dùng Steam Streaming Speakers khi bật.\nTắt tăng loa để trả lại đầu ra cũ."
            : "Trong bộ trộn, chọn Steam Streaming Speakers cho ứng dụng cần tăng. Khi tắt, chọn lại đầu ra cũ.";
    }

    private void Edited()
    {
        if (!_ready || _refreshing) return;
        Apply();
        Changed?.Invoke();
    }

    private void SliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => Edited();
    private void OptionChanged(object sender, RoutedEventArgs e) => Edited();
    private void OutputListOpened(object sender, EventArgs e) { Refresh(); StateChanged?.Invoke(); }
    private void SelectedOutputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _refreshing) return;
        _savedId = SelectedDeviceId;
        Validate();
        Sync();
        Edited();
        StateChanged?.Invoke();
    }

    private void StepClick(object sender, RoutedEventArgs e) =>
        SpeakerGain.Value = Math.Clamp(Settings.Percent + int.Parse((string)((Button)sender).Tag), SpeakerSettings.Min, SpeakerSettings.Max);
    private void PresetClick(object sender, RoutedEventArgs e) => SpeakerGain.Value = int.Parse((string)((Button)sender).Tag);
    private void CenterClick(object sender, RoutedEventArgs e) => Pan.Value = 0;
    private void ResetClick(object sender, RoutedEventArgs e) { SetControls(SpeakerSettings.Default); Edited(); }
    private void StereoClick(object sender, RoutedEventArgs e)
    {
        if (_session == null || _blocked) return;
        try
        {
            _session.TestStereo();
            _previewUntil = Environment.TickCount64 + 1550;
            StereoButton.IsEnabled = false;
            Warn(null);
        }
        catch { Warn("Chưa phát được âm thử. Kiểm tra kết nối loa rồi thử lại."); }
    }
    private void OpenMixer(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:apps-volume") { UseShellExecute = true })?.Dispose(); }
        catch { Warn("Mở Cài đặt Windows → Hệ thống → Âm thanh → Bộ trộn âm lượng."); }
    }

    internal void Block(bool value)
    {
        if (_blocked == value) return;
        _blocked = value;
        Sync();
    }

    private void Sync()
    {
        Outputs.IsEnabled = AutoRoute.IsEnabled = !Busy && !Active && !_blocked;
        StereoButton.IsEnabled = Active && !_blocked && Environment.TickCount64 >= _previewUntil;
        SpeakerPower.IsEnabled = !Busy && !_blocked && (Active || (Outputs.SelectedItem != null && _devices?.BridgeId != null));
        SpeakerPowerText.Text = Busy ? "Đang mở loa…" : Active ? "Tắt tăng loa" : "Bật tăng loa";
        AutomationProperties.SetName(SpeakerPower, SpeakerPowerText.Text);
        SpeakerPower.Background = (Brush)FindResource(Active ? "Stop" : "Accent");
        SpeakerPower.Foreground = (Brush)FindResource(Active ? "Canvas" : "OnAccent");
        if (!Active)
        {
            LevelLabel.Text = Busy ? "Đang kết nối…" : "Chưa bật loa";
            LevelLabel.Foreground = (Brush)FindResource("Muted");
            LeftMeter.SetAmplitude(0);
            RightMeter.SetAmplitude(0);
        }
    }

    private void PowerClick(object sender, RoutedEventArgs e) => Toggle();
    internal async void Toggle()
    {
        if (!_ready || Busy || _blocked) return;
        if (Active) { Stop(); return; }
        Refresh();
        if (Outputs.SelectedItem is not SpeakerDevice device || _devices?.BridgeId == null) { Failed?.Invoke(); return; }
        bool auto = Automatic;
        var settings = Settings;
        Busy = true;
        Warn(null);
        Sync();
        StateChanged?.Invoke();
        try
        {
            _session = await Task.Run(() => _open(device, settings, auto));
            _session.Settings = Settings;
            _left = _right = 0;
            _started = Environment.TickCount64;
            _limit = _signal = _previewUntil = 0;
            _timer.Start();
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Failed?.Invoke();
            Warn(ex is InvalidOperationException ? ex.Message : "Chưa mở được loa. Kiểm tra thiết bị và định dạng âm thanh Windows.");
        }
        finally
        {
            Busy = false;
            Sync();
            StateChanged?.Invoke();
        }
    }

    internal void Stop(string? message = null)
    {
        _timer.Stop();
        var running = _session;
        _session = null;
        running?.Dispose();
        if (running?.Restored == false) message = "Không trả được loa cũ. Hãy chọn lại loa thật trong Windows.";
        Sync();
        if (message != null) Failed?.Invoke();
        Warn(message);
        StateChanged?.Invoke();
    }

    private void Pump(object? sender, EventArgs args)
    {
        if (_session is not { } session) return;
        if (session.Problem is { } error) { Stop(error); return; }
        var v = session.ReadLevels();
        long now = Environment.TickCount64;
        if (v.Limited) _limit = now;
        if (Math.Max(v.Left, v.Right) > .0001f) _signal = now;
        _left = Math.Max(v.Left, _left * .72f);
        _right = Math.Max(v.Right, _right * .72f);
        if (!IsVisible) return;
        if (_previewUntil != 0 && now >= _previewUntil)
        {
            _previewUntil = 0;
            StereoButton.IsEnabled = !_blocked;
        }
        LeftMeter.SetAmplitude(_left);
        RightMeter.SetAmplitude(_right);
        bool limited = _limit > 0 && now - _limit < 750;
        bool silent = _signal == 0 || now - _signal > 1300;
        LevelLabel.Text = _previewUntil > now ? (_previewUntil - now > 830 ? "Thử bên trái" : "Thử bên phải")
            : limited ? "Đang hạ đỉnh âm" : silent ? "Đang chờ âm thanh" : "Đang phát stereo";
        if (Automatic && now - Math.Max(_started, _signal) > 5000)
            RouteNote.Text = "Chưa thấy âm thanh. Trong bộ trộn, chọn Mặc định hoặc Steam Streaming Speakers cho ứng dụng đang phát.";
        else if (Automatic && RouteNote.Text.StartsWith("Chưa thấy")) Apply();
        LevelLabel.Foreground = (Brush)FindResource(limited ? "Warn" : silent ? "Muted" : "Accent");
    }
}
