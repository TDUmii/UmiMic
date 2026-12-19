using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace UmiMic.App;

internal sealed class TrayController : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.ToolStripItem _toggle, _speaker;
    private readonly Icon _active, _idle;

    private static Icon ReadIcon(string path)
    {
        using var source = Application.GetResourceStream(new Uri($"pack://application:,,,/UmiMic;component/{path}", UriKind.Absolute)).Stream;
        using var icon = new Icon(source, 32, 32);
        return (Icon)icon.Clone();
    }

    public TrayController(Action open, Action switchMic, Action switchSpeaker, Action close)
    {
        _active = ReadIcon("UmiMic.ico");
        _idle = ReadIcon("Off.ico");
        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("Mở Umi Mic", null, (_,_) => open());
        _toggle = _menu.Items.Add("Bật tăng mic", null, (_,_) => switchMic());
        _speaker = _menu.Items.Add("Bật tăng loa", null, (_,_) => switchSpeaker());
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Dừng mic, loa và thoát", null, (_,_) => close());
        _icon = new Forms.NotifyIcon { Icon = _idle, Text = "Umi Mic • Đang tắt", ContextMenuStrip = _menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
    }

    public void Update(bool active, int percent, bool enabled, bool speaker, int speakerPercent, bool speakerEnabled)
    {
        _toggle.Enabled = enabled;
        _toggle.Text = active ? "Tắt tăng mic" : "Bật tăng mic";
        _speaker.Enabled = speakerEnabled;
        _speaker.Text = speaker ? "Tắt tăng loa" : "Bật tăng loa";
        _icon.Icon = active || speaker ? _active : _idle;
        _icon.Text = $"Umi Mic • Mic {(active ? percent + "%" : "tắt")} • Loa {(speaker ? speakerPercent + "%" : "tắt")}";
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _active.Dispose();
        _idle.Dispose();
    }
}
