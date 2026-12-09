using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;


namespace maas.Deploy;

// A value the running app needs, shown as an editable field on the resource that produces it.
// Seeded from the last deployment, editable by hand, and overwritten by the next deployment.
public sealed class DeploySetting : INotifyPropertyChanged
{
    // A setting sits one step below the header of the box it belongs to, and its label and field
    // always match each other.
    public static double TopLevelFontSize => StyleSizes.Body;
    public static double ChildFontSize => StyleSizes.Hint;

    private readonly Action<string> _onCommitted;
    private string _value;

    public DeploySetting(string label, string? value, bool isSecret, string placeholder, double fontSize, Action<string> onCommitted)
    {
        Label = label;
        _value = value ?? string.Empty;
        IsSecret = isSecret;
        Placeholder = placeholder;
        FontSize = fontSize;
        _onCommitted = onCommitted;
    }

    public string Label { get; }

    public bool IsSecret { get; }

    public string Placeholder { get; }

    public double FontSize { get; }

    // Shown and never committed, for a value that is the consequence of other settings, such as a Claude rate's Last updated.
    public bool IsReadOnly { get; init; }

    // Fills the right half of a pair when a box has an odd number of settings.
    public bool IsBlank { get; private init; }

    // What this changes and when it takes effect, on the setting rather than the box, because settings in one
    // box do not all take effect at the same moment.
    public string Note { get; init; } = string.Empty;

    public Visibility NoteVisibility
        => !IsBlank && Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility LabelVisibility => IsBlank ? Visibility.Collapsed : Visibility.Visible;

    // Secrets are never rendered, so the two controls are mutually exclusive rather than one control
    // switching modes.
    public Visibility TextVisibility => !IsBlank && !IsSecret ? Visibility.Visible : Visibility.Collapsed;

    public Visibility SecretVisibility => !IsBlank && IsSecret ? Visibility.Visible : Visibility.Collapsed;

    public static DeploySetting Blank(double fontSize)
        => new(string.Empty, null, false, string.Empty, fontSize, _ => { }) { IsBlank = true };

    // Bound two-way with LostFocus, so committing happens when the user leaves the field rather than
    // on every keystroke.
    public string Value
    {
        get => _value;
        set
        {
            string next = value?.Trim() ?? string.Empty;

            if (string.Equals(_value, next, StringComparison.Ordinal))
                return;

            _value = next;
            OnPropertyChanged();
            _onCommitted(next);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
