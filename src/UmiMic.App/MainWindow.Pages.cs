using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UmiMic.Audio;

namespace UmiMic.App;

public partial class MainWindow
{
    private void ShowPage(FrameworkElement? page)
    {
        Overlay.Visibility = page == null ? Visibility.Collapsed : Visibility.Visible;
        foreach (var item in new[] { GuidePage, TrialPage, LegalPage })
            item.Visibility = ReferenceEquals(page, item) ? Visibility.Visible : Visibility.Collapsed;
        PageScroll.ScrollToTop();
        SyncState();
    }

    private void HelpClick(object sender, RoutedEventArgs args)
    {
        if (_busy || _trial != null) return;
        if (IsOverlay) Back();
        else { ShowPage(GuidePage); GuideBack.Focus(); }
    }

    private void LegalBackClick(object sender, RoutedEventArgs args) { ShowPage(GuidePage); GuideBack.Focus(); }

    private void LicensesClick(object sender, RoutedEventArgs args)
    {
        var assembly = typeof(MainWindow).Assembly;
        var list = new List<string>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Notices.", StringComparison.Ordinal)).Order())
        {
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream == null) continue;
            using var reader = new StreamReader(stream);
            list.Add(name["Notices.".Length..] + "\n\n" + reader.ReadToEnd());
        }
        LegalText.Text = string.Join("\n\n", list);
        ShowPage(LegalPage);
        LegalText.Focus();
        LegalText.ScrollToHome();
    }

    private void SoundClick(object sender, RoutedEventArgs args)
    {
        try
        {
            var target = _devices?.HasCable == true ? "ms-settings:sound" : "https://vb-audio.com/Cable/";
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        { GuideCable.Text = "Hãy mở Cài đặt Windows, chọn Hệ thống rồi chọn Âm thanh."; }
    }

    private void TryClick(object sender, RoutedEventArgs args)
    {
        if (_busy || _session != null || IsOverlay || Updates.Installing || Speakers.Busy) return;
        ReloadDevices();
        if (SourceMic != null) _ = BeginAudio(true);
    }

    private void PrepareTrial(Microphone mic, int percent)
    {
        _trialPercent = percent;
        TrialMicName.Text = mic.Name;
        TrialState.Text = "Đang chuẩn bị";
        TrialIntro.Text = "Để 1 giây đầu cho tiếng nền, rồi nói một câu ở khoảng cách bạn thường ngồi.";
        TrialTime.Text = "5 giây";
        TrialProgress.Value = 0;
        TrialMeter.SetAmplitude(0);
        TrialMessage.Text = "Đang mở mic…";
        TrialMessage.Foreground = ColorOf("Muted");
        ReviewTone.Visibility = Visibility.Collapsed;
        ReviewTone.Tone = MainTone.Tone;
        SuggestionButton.Visibility = Visibility.Collapsed;
        TrialBack.Content = "Huỷ";
        TrialBack.Foreground = ColorOf("Ink");
        TrialBack.IsEnabled = RetryButton.IsEnabled = PlaybackRow.IsEnabled = false;
        _trialFiltered = Denoise.IsChecked == true;
        SetPlaybackLabels();
        ShowPage(TrialPage);
    }

    private void SetPlaybackLabels()
    {
        OriginalButton.Content = "Giọng gốc";
        UnfilteredButton.Visibility = _trialFiltered ? Visibility.Visible : Visibility.Collapsed;
        ComparisonColumn.Width = _trialFiltered ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        ComparisonGap.Width = new GridLength(_trialFiltered ? 9 : 0);
        UnfilteredButton.Content = "Chưa lọc";
        BoostedButton.Content = ReviewTone.Tone.Mode switch
        {
            ToneMode.Warm => "Nghe ấm",
            ToneMode.Deep => "Nghe trầm",
            _ => _trialFiltered ? "Đã lọc" : $"Nghe {_trialPercent}%"
        };
    }

    private void FinishTrial()
    {
        StopAudio();
        TrialTime.Text = "5 giây";
        TrialMeter.SetAmplitude(0);
        TrialProgress.Value = 1;
        TrialState.Text = "Đã thu xong";
        TrialIntro.Text = $"Đeo tai nghe rồi nhấn nút nghe bên phải. Bạn có thể đổi chất giọng khi đang nghe ở mức {_trialPercent}%.";
        ReviewTone.Visibility = Visibility.Visible;
        TrialBack.Content = "Quay lại";
        PlaybackRow.IsEnabled = RetryButton.IsEnabled = TrialBack.IsEnabled = true;
        if (_trial?.RecommendedPercent is int suggestion)
        {
            TrialMessage.Text = suggestion == _trialPercent
                ? $"Mức {_trialPercent}% phù hợp với mẫu vừa thu. Bạn có thể nghe hai bản để so sánh."
                : $"Gợi ý {suggestion}% cho khoảng cách này. Bạn có thể nghe thử trước khi chọn.";
            if (suggestion != _trialPercent)
            {
                SuggestionButton.Content = $"Dùng mức {suggestion}%";
                SuggestionButton.Visibility = Visibility.Visible;
            }
        }
        else TrialMessage.Text = "Chưa phân biệt rõ giọng nói với âm nền. Hãy thử lại, nghỉ một nhịp rồi nói một câu.";
        SyncState();
    }

    private void ReviewToneChanged(object? sender, EventArgs args)
    {
        if (!_ready || _trial?.Complete != true || _session != null || _busy) return;
        bool changed = ReviewTone.Tone != MainTone.Tone;
        TrialBack.Content = changed ? "Dùng giọng này" : "Quay lại";
        TrialBack.Foreground = ColorOf(changed ? "Accent" : "Ink");
        if (_trial.RecommendedPercent is int suggestion)
            SuggestionButton.Content = changed ? $"Dùng giọng này ở {suggestion}%" : $"Dùng mức {suggestion}%";
        if (_player != null && _listening == BoostedButton)
        {
            _player.Tone = ReviewTone.Tone;
            TrialState.Text = TonePlayingLabel();
        }
        else
        {
            SetPlaybackLabels();
            if (_listening != null) _listening.Content = "Dừng nghe";
        }
    }

    private string TonePlayingLabel() => ReviewTone.Tone.Mode switch
    {
        ToneMode.Warm => $"Giọng ấm · {ReviewTone.Tone.Amount}%",
        ToneMode.Deep => $"Giọng trầm · {ReviewTone.Tone.Amount}%",
        _ => _trialFiltered ? "Đang nghe bản đã lọc" : "Đang nghe bản đã tăng"
    };

    private void StopPlayer()
    {
        var old = _player;
        _player = null;
        old?.Dispose();
        if (old != null)
        {
            _timer.Stop();
            TrialState.Text = "Đã thu xong";
            _listening = null;
            SetPlaybackLabels();
        }
    }

    private void ListenClick(object sender, RoutedEventArgs args)
    {
        if (_trial?.Complete != true || _session != null || _busy) return;
        bool stopOnly = _player != null && ReferenceEquals(sender, _listening);
        StopPlayer();
        if (stopOnly) return;
        try
        {
            bool processed = ReferenceEquals(sender, BoostedButton);
            bool dry = ReferenceEquals(sender, UnfilteredButton);
            string? output = Speakers.Active ? Speakers.SelectedDeviceId : null;
            _player = dry ? _trial.ListenUnfiltered(_trialPercent, output)
                : processed ? _trial.ListenTone(_trialPercent, ReviewTone.Tone, output) : _trial.Listen(false, output);
            _listening = (Button)sender;
            TrialState.Text = dry ? "Đang nghe bản chưa lọc" : processed
                ? TonePlayingLabel() : "Đang nghe bản gốc";
            ((Button)sender).Content = "Dừng nghe";
            _timer.Start();
        }
        catch (Exception ex) { TrialMessage.Text = MicSession.Describe(ex); }
    }

    private void RetryClick(object sender, RoutedEventArgs args)
    {
        if (_busy || _session != null) return;
        StopPlayer();
        _trial?.Dispose();
        _trial = null;
        _ = BeginAudio(true);
    }

    private void SuggestClick(object sender, RoutedEventArgs args)
    {
        if (_trial?.RecommendedPercent is int value) Gain.Value = value;
        EndTrialClick(sender, args);
    }

    private void EndTrialClick(object sender, RoutedEventArgs args)
    {
        if (_trial?.Complete == true && _session == null && ReviewTone.IsVisible)
            MainTone.Tone = ReviewTone.Tone;
        Back();
    }

    private void BackClick(object sender, RoutedEventArgs args) => Back();
    private void Back()
    {
        if (_busy) return;
        if (LegalPage.Visibility == Visibility.Visible) { ShowPage(GuidePage); return; }
        if (_trial != null)
        {
            StopAudio();
            _trial.Dispose();
            _trial = null;
        }
        ShowPage(null);
        if (SpeakerTab.IsChecked == true) Speakers.SpeakerPower.Focus();
        else if (UpdateTab.IsChecked == true) Updates.CheckUpdate.Focus();
        else PowerButton.Focus();
    }

    private void OnPreviewKey(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && IsOverlay) { Back(); args.Handled = true; return; }
        if (args.Key == Key.F1 && HelpButton.IsEnabled) { HelpClick(sender, args); args.Handled = true; return; }
        if (args.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control && !args.IsRepeat)
        { ToggleSpeaker(); args.Handled = true; }
        if (args.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control && !args.IsRepeat)
        { Toggle(); args.Handled = true; }
    }

    private void WindowStateChanged(object? sender, EventArgs args)
    {
        if (!_ready || _closing) return;
        if (WindowState == WindowState.Minimized)
        {
            if (IsOverlay && !_busy)
            {
                Back();
                if (IsOverlay) Back();
            }
            if (_tray != null) Hide();
            _timer.Interval = TimeSpan.FromMilliseconds(350);
        }
        else _timer.Interval = TimeSpan.FromMilliseconds(50);
    }

    internal void BringBack()
    {
        if (_closing) return;
        if (!IsVisible) Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void MinimizeClick(object sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;
    private void CloseClick(object sender, RoutedEventArgs args) => Close();

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs args)
    {
        // Let the worker return its lease or clean up a partial download before shutdown.
        if (!Speakers.Busy && !Updates.Busy) return;
        args.Cancel = true;
        _closePending = true;
        Updates.Cancel();
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        _closing = true;
        _operation++;
        Speakers.Stop();
        _timer.Stop();
        _persist.Stop();
        StopAudio();
        if (!_busy) _trial?.Dispose();
        _trial = null;
        _tray?.Dispose();
        _tray = null;
        SaveSettings();
    }
}
