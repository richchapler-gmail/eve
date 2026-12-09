using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace maas.Controls;

// A row a page's check box picks, so one bar of buttons at the top acts on the rows checked, as Deploy does.
public interface ICheckableRow : INotifyPropertyChanged
{
    bool IsChecked { get; set; }
}

// The step a source is running, so its badge can say what it is doing.
public enum SourceStep
{
    None,
    Download,
    Import,
    Stage,
    Purge
}

public static class CheckedRows
{
    // The bar's own box: ticked when every row is, empty when none is, and in between otherwise.
    public static bool? AllState(IReadOnlyCollection<bool> checks)
        => checks.Count > 0 && checks.All(check => check) ? true : checks.Any(check => check) ? null : false;

    // The one check box's mark: a tick when checked, a dash when some of what it stands for is, nothing when none is.
    public static string Glyph(bool? isChecked) => isChecked switch { true => "\uE73E", null => "\uE738", _ => string.Empty };

    // A downloaded source's one badge: the step under way with its progress, a failure until the next step, otherwise how far it has got.
    // Shared by a lexicon, a benchmark set and a contest source, which all go download, then import.
    public static (BadgeState State, string Text) SourceBadge(bool downloaded, bool? imported, SourceStep running, string progress, bool failed)
    {
        if (running != SourceStep.None)
        {
            string verb = Doing(running).ToUpperInvariant();
            // Progress with no number in it is only the step's own name again, as "downloading", so the badge says the step once.
            // A colon after the step and the progress as written.
            return (BadgeState.Running, progress.Any(char.IsDigit) ? $"{verb}: {progress}" : verb);
        }
        if (failed)
            return (BadgeState.Error, "FAILED");
        if (imported == true)
            return (BadgeState.Confirmed, "IMPORTED");
        return downloaded
            ? (BadgeState.Unconfirmed, imported is null ? "DOWNLOADED" : "DOWNLOADED, NOT IMPORTED")
            : (BadgeState.Unconfirmed, "NOT DOWNLOADED");
    }

    // A step named as a card's Action names it, Download, Import, Stage or Purge; an unnamed step is an import, the one step every source has.
    public static SourceStep StepOf(string action) => action switch
    {
        "Download" => SourceStep.Download,
        "Stage" => SourceStep.Stage,
        "Purge" => SourceStep.Purge,
        _ => SourceStep.Import
    };

    // The step as it is said while it runs, the same word on the badge and in the details.
    public static string Doing(SourceStep step) => step switch
    {
        SourceStep.Download => "downloading",
        SourceStep.Import => "importing",
        SourceStep.Stage => "staging",
        _ => "purging"
    };

    public static string Doing(string action) => Doing(StepOf(action));
}
