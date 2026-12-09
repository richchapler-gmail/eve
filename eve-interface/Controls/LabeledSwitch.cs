using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas.Controls;

// eve's one switch: its words first, then the switch to their right, as a setting reads, "Auto Refresh" then on or off; the words stay put
// whichever way it is set, where a ToggleSwitch's own content sits after the knob.
public sealed class LabeledSwitch : UserControl
{
    private readonly TextBlock _words = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleSwitch _switch = new() { OnContent = null, OffContent = null, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };

    public event EventHandler? Toggled;

    public LabeledSwitch()
    {
        _words.FontSize = StyleSizes.Body;
        _words.Foreground = StyleBrushes.Named("LabelTextBrush");
        _switch.Toggled += (_, _) => Toggled?.Invoke(this, EventArgs.Empty);
        Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _words, _switch } };
    }

    // The switch's words, "Auto Refresh"; also its name to a screen reader.
    public string Label
    {
        get => _words.Text;
        set
        {
            _words.Text = value;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_switch, value);
        }
    }

    public bool IsOn { get => _switch.IsOn; set => _switch.IsOn = value; }

    public bool IsSwitchLoaded => _switch.IsLoaded;
}
