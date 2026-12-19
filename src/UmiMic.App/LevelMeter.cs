using System.Windows;
using System.Windows.Media;

namespace UmiMic.App;

public sealed class LevelMeter : FrameworkElement
{
    private static readonly Brush Inactive = Frozen(56, 70, 78);
    private static readonly Brush Healthy = Frozen(92, 231, 182);
    private static readonly Brush Strong = Frozen(255, 202, 118);
    private static readonly Brush Hot = Frozen(255, 144, 132);
    private int _segments;
    private const int Count = 40;

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var bsh = new SolidColorBrush(Color.FromRgb(r, g, b));
        bsh.Freeze();
        return bsh;
    }

    public void SetAmplitude(float amplitude)
    {
        int scaled = (int)Math.Round(Count * Math.Clamp((Audio.Boost.Db(amplitude) + 60f) / 60f, 0f, 1f));
        if (_segments == scaled) return;
        _segments = scaled;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        const double gap = 3;
        var step = (ActualWidth + gap) / Count;
        if (step <= gap) return;
        for (int i = 0; i < Count; i++)
        {
            var brush = i >= _segments ? Inactive : i < 34 ? Healthy : i < 38 ? Strong : Hot;
            var x = Math.Round(i * step);
            var w = Math.Max(1, Math.Round((i + 1) * step) - gap - x);
            dc.DrawRoundedRectangle(brush, null, new Rect(x, 0, w, ActualHeight), 1.8, 1.8);
        }
    }
}
