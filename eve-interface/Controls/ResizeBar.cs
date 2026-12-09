using System;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas.Controls;

// A bar dragged up or down to set the height of the pane below it; the pane grows as the bar rises.
// A control of its own so the next page that needs one sets its Target rather than writing pointer code again.
public sealed class ResizeBar : Grid
{
    private double? _pressedAt;
    private double _heightAtPress;

    public FrameworkElement? Target { get; set; }
    public double MinTargetHeight { get; set; } = 80;

    // The share of the bar's parent the pane may take, so the list above it never drags shut.
    public double MaxTargetShare { get; set; } = 0.8;

    public ResizeBar()
    {
        Height = 10;
        Background = new SolidColorBrush(Colors.Transparent);
        Children.Add(new Border { Width = 48, Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xC4, 0xC9, 0xD0)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
        ToolTipService.SetToolTip(this, "Drag to make the pane below taller or shorter");
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) => _pressedAt = null;
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (Target is null)
            return;
        _pressedAt = e.GetCurrentPoint(null).Position.Y;
        _heightAtPress = Target.ActualHeight;
        CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedAt is not { } pressedAt || Target is null)
            return;
        double room = Parent is FrameworkElement parent && parent.ActualHeight > 0 ? parent.ActualHeight * MaxTargetShare : double.PositiveInfinity;
        Target.MaxHeight = double.PositiveInfinity;
        Target.Height = Math.Clamp(_heightAtPress + pressedAt - e.GetCurrentPoint(null).Position.Y, MinTargetHeight, Math.Max(MinTargetHeight, room));
        e.Handled = true;
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        _pressedAt = null;
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }
}
