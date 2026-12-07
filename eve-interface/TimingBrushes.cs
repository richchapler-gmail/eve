using eve.Data;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace eve;

// One colour per stage, the same on every row's bar; a wait between stages, and the wait before the clock, are pale grey.
public static class TimingBrushes
{
    public static Brush Stage(string stage) => new SolidColorBrush(stage switch
    {
        TurnTimings.Analyze => Color.FromArgb(0xFF, 0x63, 0x66, 0xF1),
        TurnTimings.Enrich => Color.FromArgb(0xFF, 0x0E, 0xA5, 0xE9),
        TurnTimings.Submit => Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B),
        TurnTimings.MemoryParameters => Color.FromArgb(0xFF, 0x8B, 0x5C, 0xF6),
        TurnTimings.Pricing => Color.FromArgb(0xFF, 0xEC, 0x48, 0x99),
        TurnTimings.Synthesize => Color.FromArgb(0xFF, 0x10, 0xB9, 0x81),
        TurnTimings.Deliver => Color.FromArgb(0xFF, 0x9C, 0xA3, 0xAF),
        TurnTimingAnalysis.PromptToAnswer => Color.FromArgb(0xFF, 0x11, 0x18, 0x27),
        "" or TurnTimingAnalysis.Before => Color.FromArgb(0xFF, 0xE5, 0xE7, 0xEB),
        _ => Step(stage)
    });

    // A stage with no colour of its own, as each of enrich_prompt's steps, takes one of these by its name, the same name the same colour on every row.
    private static readonly Color[] Steps =
    [
        Color.FromArgb(0xFF, 0x0E, 0xA5, 0xE9), Color.FromArgb(0xFF, 0x63, 0x66, 0xF1), Color.FromArgb(0xFF, 0x10, 0xB9, 0x81), Color.FromArgb(0xFF, 0xF5, 0x9E, 0x0B),
        Color.FromArgb(0xFF, 0xEC, 0x48, 0x99), Color.FromArgb(0xFF, 0x8B, 0x5C, 0xF6), Color.FromArgb(0xFF, 0x14, 0xB8, 0xA6), Color.FromArgb(0xFF, 0xEF, 0x44, 0x44),
    ];

    // Summed by hand, since a string's own hash changes from run to run and the colours must not.
    private static Color Step(string stage)
    {
        int sum = 0;
        foreach (char letter in stage ?? string.Empty)
            sum = (sum * 31 + letter) % 1_000_003;
        return Steps[sum % Steps.Length];
    }
}
