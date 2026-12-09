using Microsoft.UI.Xaml.Media;

namespace maas;

// The state theme's brushes by state, so the footer and the badges draw one state in one set of colours from Styles.xaml.
public static class StateTheme
{
    public const string Resting = "Resting";
    public const string Running = "Running";
    public const string Done = "Done";
    public const string Failed = "Failed";

    public static Brush Fill(string state) => StyleBrushes.Named($"State{state}FillBrush");

    public static Brush Edge(string state) => StyleBrushes.Named($"State{state}EdgeBrush");

    public static Brush Text(string state) => StyleBrushes.Named($"State{state}TextBrush");
}
