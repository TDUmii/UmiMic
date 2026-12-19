using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using UmiMic.Audio;

namespace UmiMic.App;

public partial class TonePicker : UserControl
{
    private bool _prepared, _updating;
    public event EventHandler? ToneChanged;

    public TonePicker()
    {
        InitializeComponent();
        _prepared = true;
        Tone = new(ToneMode.Natural, VoiceTone.DefaultAmount);
    }

    public VoiceTone Tone
    {
        get => new(DeepTone.IsChecked == true ? ToneMode.Deep :
            WarmTone.IsChecked == true ? ToneMode.Warm : ToneMode.Natural, (int)Math.Round(ToneAmount.Value));
        set
        {
            var old = Tone;
            var next = value.Validated;
            _updating = true;
            try
            {
                (next.Mode switch
                {
                    ToneMode.Warm => WarmTone,
                    ToneMode.Deep => DeepTone,
                    _ => NaturalTone
                }).IsChecked = true;
                ToneAmount.Value = next.Amount;
            }
            finally { _updating = false; }
            Refresh(old != next);
        }
    }

    private void ModeChanged(object sender, RoutedEventArgs args) => Refresh(true);
    private void AmountChanged(object sender, RoutedPropertyChangedEventArgs<double> args) => Refresh(true);
    private void Refresh(bool notify)
    {
        if (!_prepared || _updating) return;
        var tone = Tone;
        bool natural = tone.Mode == ToneMode.Natural;
        AmountRow.Visibility = natural ? Visibility.Collapsed : Visibility.Visible;
        NaturalHint.Visibility = natural ? Visibility.Visible : Visibility.Collapsed;
        string caption = tone.Mode == ToneMode.Deep ? "Độ trầm" : "Độ ấm";
        AmountLabel.Text = caption;
        AmountValue.Text = $"{tone.Amount}%";
        AutomationProperties.SetName(ToneAmount, caption);
        AutomationProperties.SetHelpText(ToneAmount, AmountValue.Text);
        ToneAmount.ToolTip = tone.Mode == ToneMode.Deep
            ? $"Hạ {-tone.Semitones:0.##} bán âm. Kéo về 0% để giữ nguyên giọng."
            : "Kéo sang phải để giọng đầy và dịu hơn. 0% giữ nguyên giọng.";
        if (notify) ToneChanged?.Invoke(this, EventArgs.Empty);
    }
}
