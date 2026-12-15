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

    // The one check box's mark: a tick when checked, a dash when some of what it stands for is, nothing when none is.
    public static string Glyph(bool? isChecked) => isChecked switch { true => "\uE73E", null => "\uE738", _ => string.Empty };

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
