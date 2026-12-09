using System;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace maas.Controls;

// A setting as a slider with its number beside it, on Enrich Settings and in the evaluation editor; Text reads and writes it as a text box would,
// and with AllowsBlank a ticked box means blank, the value saved on Enrich Settings.
public sealed class SettingSlider : UserControl
{
    private readonly Slider _slider = new() { Minimum = 0, Maximum = 1, StepFrequency = 0.01, SmallChange = 0.01, LargeChange = 0.1, Width = 180, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _number = new() { Width = 36, Foreground = new SolidColorBrush(Colors.Black), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _configure = new() { Content = "Enrich Settings", Foreground = new SolidColorBrush(Colors.Black), Visibility = Visibility.Collapsed };

    public SettingSlider()
    {
        _slider.ValueChanged += (_, _) =>
        {
            _number.Text = Shown(_slider.Value);
            ValueChanged?.Invoke(this, EventArgs.Empty);
        };
        _configure.Checked += (_, _) => ShowBlank(true);
        _configure.Unchecked += (_, _) => ShowBlank(false);
        // The editor's field look, 28 high with body-size words, so the slider sits on the same line as the boxes beside it.
        if (Application.Current.Resources.TryGetValue("FieldCheckBoxStyle", out var style) && style is Style checkStyle)
            _configure.Style = checkStyle;
        if (Application.Current.Resources.TryGetValue("BodyFontSize", out var size) && size is double body)
            _number.FontSize = body;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Height = 28, VerticalAlignment = VerticalAlignment.Top };
        row.Children.Add(_slider);
        row.Children.Add(_number);
        row.Children.Add(_configure);
        Content = row;
        _number.Text = Shown(_slider.Value);
    }

    // Raised whenever the slider moves, for a page that acts on the value at once rather than on Save.
    public event EventHandler? ValueChanged;

    public double Value => _slider.Value;

    // The number's colour, black on a white page and light on a dark one such as Graph's side bar.
    public Brush Ink
    {
        get => _number.Foreground;
        set => _number.Foreground = value;
    }

    // The range and the step; the similarity threshold's 0 to 1 in hundredths unless a page says otherwise.
    public double Minimum
    {
        get => _slider.Minimum;
        set => _slider.Minimum = value;
    }

    public double Maximum
    {
        get => _slider.Maximum;
        set => _slider.Maximum = value;
    }

    public double Step
    {
        get => _slider.StepFrequency;
        set
        {
            _slider.StepFrequency = value;
            _slider.SmallChange = value;
            _slider.LargeChange = value * 10;
            _number.Text = Shown(_slider.Value);
        }
    }

    // A share shown as a percent in steps of 5, "30%", while Text still reads and writes the fraction, so nothing that stores it changes.
    public bool Percent
    {
        get => _percent;
        set
        {
            _percent = value;
            if (value)
            {
                Step = 0.05;
                _number.Width = 44;
            }
            _number.Text = Shown(_slider.Value);
        }
    }

    private bool _percent;

    // Whether the slider may stand for none of its own, so the evaluation editor can still mean the saved threshold.
    public bool AllowsBlank
    {
        get => _configure.Visibility == Visibility.Visible;
        set => _configure.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    // The value as text, "0.5", or empty while the Enrich Settings box is ticked; anything that is not a number is read as blank.
    public string Text
    {
        get => AllowsBlank && _configure.IsChecked == true ? string.Empty : Format(_slider.Value);
        set
        {
            bool blank = !double.TryParse(value?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double threshold);
            if (!blank)
                _slider.Value = Math.Clamp(threshold, _slider.Minimum, _slider.Maximum);
            if (AllowsBlank)
                _configure.IsChecked = blank;
            ShowBlank(AllowsBlank && blank);
        }
    }

    private void ShowBlank(bool blank)
    {
        _slider.IsEnabled = !blank;
        _number.Opacity = blank ? 0.45 : 1;
    }

    private string Shown(double value) => _percent ? maas.Data.SettingPercent.Text(value) : Format(value);

    // A whole step shows a whole number, so a count of turns reads "5" and a share "0.35".
    private string Format(double value)
        => _slider.StepFrequency >= 1
            ? Math.Round(value).ToString("0", CultureInfo.InvariantCulture)
            : Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
}

