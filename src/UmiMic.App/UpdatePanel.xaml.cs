using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UmiMic.App;

public partial class UpdatePanel : UserControl
{
    private UpdateNotice? _notice;
    private CancellationTokenSource? _cancel;
    private bool _audio;
    internal bool Busy => _cancel != null;
    internal bool Installing { get; private set; }
    internal event Action? StateChanged, Restart;
    internal Func<CancellationToken, Task<UpdateNotice>> Lookup { get; set; } = t => UpdateService.Latest(t);

    public UpdatePanel()
    {
        InitializeComponent();
        VersionLabel.Text = $"Phiên bản {UpdateService.Current}";
        EditionLabel.Text = UpdateService.Edition == "standalone" ? "Standalone" : "Lite";
    }

    internal void SetAudio(bool audio)
    {
        _audio = audio;
        bool blocked = _notice != null && audio;
        BusyNote.Visibility = blocked ? Visibility.Visible : Visibility.Collapsed;
        CheckUpdate.IsEnabled = !Busy && !blocked && !Installing;
    }

    private void Show(string title, string detail, string color = "Ink")
    {
        Headline.Text = title;
        Headline.Foreground = (Brush)FindResource(color);
        Detail.Text = detail;
    }

    private void Sync()
    {
        CheckUpdate.Content = Installing ? "Đang cập nhật…" : Busy ? "Đang kiểm tra…"
            : _notice == null ? "Kiểm tra cập nhật" : $"Tải và cài đặt {_notice.Version}";
        CancelUpdate.Visibility = Busy ? Visibility.Visible : Visibility.Collapsed;
        Releases.Visibility = Busy ? Visibility.Collapsed : Visibility.Visible;
        DownloadBar.Visibility = Installing ? Visibility.Visible : Visibility.Collapsed;
        SetAudio(_audio);
        StateChanged?.Invoke();
    }

    private async void CheckClick(object sender, RoutedEventArgs e)
    {
        if (Busy || Installing || (_notice != null && _audio)) return;
        using var cancellation = new CancellationTokenSource();
        _cancel = cancellation;
        Installing = _notice != null;
        DownloadBar.Value = 0;
        Sync();
        string? work = null;
        bool launched = false;
        try
        {
            if (_notice == null)
            {
                Show("Đang kiểm tra…", "Đang lấy thông tin bản phát hành từ GitHub.");
                var found = await Lookup(cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if (found.Version > UpdateService.Current)
                {
                    _notice = found;
                    Show($"Đã có Umi Mic {found.Version}",
                        $"Gói {EditionLabel.Text} · {found.Package.Length / 1048576d:0.0} MB. Sau khi tải và kiểm tra, ứng dụng sẽ tự mở lại.", "Accent");
                }
                else Show("Bạn đang dùng bản mới nhất", $"Đã kiểm tra phiên bản {found.Version} trên GitHub lúc {DateTime.Now:HH:mm}.", "Accent");
            }
            else
            {
                Show($"Đang tải Umi Mic {_notice.Version}", "Đang kết nối với GitHub…");
                var progress = new Progress<int>(n =>
                {
                    if (_cancel != cancellation || cancellation.IsCancellationRequested) return;
                    DownloadBar.Value = n;
                    Detail.Text = n < 100 ? $"Đã tải {n}%." : "Đang kiểm tra gói cài đặt…";
                });
                work = await UpdateInstaller.Prepare(_notice, progress, cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if (_audio) throw new InvalidOperationException("Hãy tắt mic và loa trước khi cài đặt.");
                UpdateInstaller.Start(work);
                launched = true;
            }
        }
        catch (OperationCanceledException)
        {
            Show(cancellation.IsCancellationRequested ? "Đã huỷ" : "Kết nối quá lâu",
                "Phiên bản hiện tại vẫn được giữ nguyên. Bạn có thể thử lại.");
        }
        catch (Exception ex)
        {
            string reason = ex switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests }
                    => "GitHub đang giới hạn lượt kiểm tra. Hãy thử lại sau hoặc mở trang phiên bản bên dưới.",
                HttpRequestException { StatusCode: HttpStatusCode.NotFound }
                    => "Chưa tìm thấy bản phát hành đầy đủ trên GitHub. Hãy thử lại sau.",
                HttpRequestException => "Hãy kiểm tra kết nối mạng hoặc mở trang GitHub bên dưới.",
                UnauthorizedAccessException or IOException => "Kiểm tra dung lượng và quyền ghi thư mục. Bạn cũng có thể tải bản ZIP trên GitHub.",
                InvalidOperationException => ex.Message,
                _ => "Không xác minh được gói cập nhật. Hãy thử kiểm tra lại hoặc mở trang GitHub."
            };
            Show(Installing ? "Chưa thể cài đặt" : "Chưa thể kiểm tra", reason, "Warn");
            _notice = null;
        }
        finally
        {
            if (!launched && work != null) UpdateInstaller.Cleanup(work);
            _cancel = null;
            Installing = launched;
            Sync();
            if (launched) Restart?.Invoke();
        }
    }

    internal void Cancel() => _cancel?.Cancel();
    private void CancelClick(object sender, RoutedEventArgs e) => Cancel();
    private void ReleasesClick(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(UpdateService.Releases) { UseShellExecute = true })?.Dispose(); }
        catch { Show("Không mở được trình duyệt", UpdateService.Releases, "Warn"); }
    }
}
