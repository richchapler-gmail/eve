using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI;
using Windows.UI;

namespace maas;

// The box around an open group's rows, which is the only thing on screen marking what the count counted.
// One converter with a parameter, so the border and the padding cannot disagree about which rows are members.
public sealed class GroupMemberBoxConverter : IValueConverter
{
    // Left edge only, and thick enough to read as a bracket rather than a hairline. A full border per
    // row would draw a line between every pair of adjacent members and read as a table, not a group.
    private static readonly Thickness MemberBorder = new(3, 0, 0, 0);
    private static readonly Thickness NoBorder = new(0);

    private static readonly Thickness MemberMargin = new(18, 0, 0, 0);
    private static readonly Thickness NoMargin = new(0);

    private static readonly SolidColorBrush Edge = new(Color.FromArgb(0xFF, 0x7A, 0x9C, 0xC6));
    private static readonly SolidColorBrush Fill = new(Color.FromArgb(0x22, 0x7A, 0x9C, 0xC6));
    private static readonly SolidColorBrush None = new(Colors.Transparent);

    private static readonly CornerRadius MemberCorners = new(6);
    private static readonly CornerRadius NoCorners = new(0);

    public object Convert(object value, System.Type targetType, object parameter, string language)
    {
        bool member = value is true;
        string kind = parameter as string ?? string.Empty;

        return kind switch
        {
            "BorderThickness" => member ? MemberBorder : NoBorder,
            "BorderBrush" => member ? Edge : None,
            "Background" => member ? Fill : None,
            "CornerRadius" => member ? MemberCorners : NoCorners,
            "Margin" => member ? MemberMargin : NoMargin,

            // A parameter nobody recognises is a typo in the XAML, and a typo that silently returned
            // something plausible would draw a box that is subtly wrong and never be noticed.
            _ => throw new System.ArgumentException(
                $"GroupMemberBoxConverter was asked for '{kind}', which is not one of BorderThickness, "
                + "BorderBrush, Background, CornerRadius or Margin.",
                nameof(parameter))
        };
    }

    public object ConvertBack(object value, System.Type targetType, object parameter, string language)
        => throw new System.NotSupportedException("The box follows the row and is not set from the view.");
}
