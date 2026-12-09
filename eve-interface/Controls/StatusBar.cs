using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas.Controls;

// The one status bar: a state, one line and the progress of what is running, all drawn in the state's colours so
// nothing on it keeps a colour of its own; the one progress bar in the app is its top edge. The shape lives in Themes/Generic.xaml.
public sealed class StatusBar : Control
{
    public StatusBar()
    {
        DefaultStyleKey = typeof(StatusBar);
        Apply();
    }

    public static readonly DependencyProperty StateProperty = Register(nameof(State), typeof(string), StateTheme.Resting);

    // One of StateTheme's four: Resting, Running, Done or Failed.
    public string State
    {
        get => (string)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public static readonly DependencyProperty LineProperty = Register(nameof(Line), typeof(string), string.Empty);

    public string Line
    {
        get => (string)GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    public static readonly DependencyProperty IsRunningProperty = Register(nameof(IsRunning), typeof(bool), false);

    public bool IsRunning
    {
        get => (bool)GetValue(IsRunningProperty);
        set => SetValue(IsRunningProperty, value);
    }

    // True while the work does not know how far along it is, so the bar moves rather than fills.
    public static readonly DependencyProperty IsIndeterminateProperty = DependencyProperty.Register(
        nameof(IsIndeterminate), typeof(bool), typeof(StatusBar), new PropertyMetadata(true));

    public bool IsIndeterminate
    {
        get => (bool)GetValue(IsIndeterminateProperty);
        set => SetValue(IsIndeterminateProperty, value);
    }

    public static readonly DependencyProperty PercentProperty = DependencyProperty.Register(
        nameof(Percent), typeof(double), typeof(StatusBar), new PropertyMetadata(0d));

    public double Percent
    {
        get => (double)GetValue(PercentProperty);
        set => SetValue(PercentProperty, value);
    }

    // Set from the properties above, so the template binds to plain values rather than converting them.
    public static readonly DependencyProperty LineVisibilityProperty = DependencyProperty.Register(
        nameof(LineVisibility), typeof(Visibility), typeof(StatusBar), new PropertyMetadata(Visibility.Collapsed));

    public Visibility LineVisibility
    {
        get => (Visibility)GetValue(LineVisibilityProperty);
        private set => SetValue(LineVisibilityProperty, value);
    }

    public static readonly DependencyProperty RunningVisibilityProperty = DependencyProperty.Register(
        nameof(RunningVisibility), typeof(Visibility), typeof(StatusBar), new PropertyMetadata(Visibility.Collapsed));

    public Visibility RunningVisibility
    {
        get => (Visibility)GetValue(RunningVisibilityProperty);
        private set => SetValue(RunningVisibilityProperty, value);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        Apply();
    }

    private static DependencyProperty Register(string name, System.Type type, object fallback)
        => DependencyProperty.Register(name, type, typeof(StatusBar), new PropertyMetadata(fallback, (d, _) => ((StatusBar)d).Apply()));

    private void Apply()
    {
        string state = string.IsNullOrEmpty(State) ? StateTheme.Resting : State;
        Background = StateTheme.Fill(state);
        BorderBrush = StateTheme.Edge(state);
        Foreground = StateTheme.Text(state);
        LineVisibility = string.IsNullOrEmpty(Line) ? Visibility.Collapsed : Visibility.Visible;
        RunningVisibility = IsRunning ? Visibility.Visible : Visibility.Collapsed;
        // The line is set here rather than bound, so what it says and whether it shows never wait on a binding.
        if (GetTemplateChild("PART_Line") is TextBlock line)
        {
            line.Text = Line ?? string.Empty;
            line.Foreground = Foreground;
            line.Visibility = LineVisibility;
            ToolTipService.SetToolTip(line, string.IsNullOrEmpty(Line) ? null : Line);
        }
    }
}
