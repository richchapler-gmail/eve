using eve.Data;
using Microsoft.UI.Xaml.Media;

namespace eve;

// One piece of a row's timing bar as the Transcript tab binds it: its width, its stage's colour and its labels.
public sealed class TimingBarPieceView(TimingBarPiece piece)
{
    public double Width { get; } = piece.Width;

    public Brush Brush { get; } = TimingBrushes.Stage(piece.Stage);

    public string Label { get; } = $"{(piece.Stage.Length > 0 ? TurnTimingAnalysis.DisplayName(piece.Stage) : "waiting")} {TurnTimingAnalysis.Seconds(piece.Ms)}";

    // Every piece says its stage above its stage's whole length, centred on the piece and free to run past a narrow one; a wait says nothing.
    public string Name { get; } = TurnTimingAnalysis.DisplayName(piece.Stage);

    public string Seconds { get; } = piece.Stage.Length > 0 ? TurnTimingAnalysis.Seconds(piece.StageMs > 0 ? piece.StageMs : piece.Ms) : string.Empty;

    public double NameLeft => TurnTimingAnalysis.CentredLeft(Name, Width);

    public double SecondsLeft => TurnTimingAnalysis.CentredLeft(Seconds, Width);
}
