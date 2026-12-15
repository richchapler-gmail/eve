using System.Collections.Generic;
using System.Linq;
using maas.Deploy;

namespace maas.Tests;

// The badges and check boxes the pages share, executed here rather than asserted against source text.
public sealed class DeployTreeFilterTests
{

    // The app's one check box draws its mark from IsChecked alone.
    [Theory]
    [InlineData(true, "\uE73E")]    // checked: a tick
    [InlineData(null, "\uE738")]    // some of what it stands for: a dash
    [InlineData(false, "")]          // unchecked: nothing
    public void A_check_box_marks_checked_with_a_tick_and_some_with_a_dash(bool? isChecked, string glyph)
        => Assert.Equal(glyph, maas.Controls.CheckedRows.Glyph(isChecked));

    // A step is said with one word wherever it shows, the badge, the details and the status bar, so they never disagree.
    [Theory]
    [InlineData("Download", "downloading")] // a named step
    [InlineData("Purge", "purging")]        // the last named step
    [InlineData("", "importing")]           // an unnamed step is an import
    public void A_step_is_said_the_same_everywhere(string action, string said)
        => Assert.Equal(said, maas.Controls.CheckedRows.Doing(action));

    // Steps read newest first, on screen and when copied, so the latest is where the eye lands.
    [Fact]
    public void Steps_read_newest_first()
        => Assert.Equal($"third{System.Environment.NewLine}second{System.Environment.NewLine}first", maas.Controls.StepLines.NewestFirst(["first", "second", "third"]));
}
