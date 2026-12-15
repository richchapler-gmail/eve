using System.Collections.Generic;
using System.Linq;
using maas.Deploy;

namespace maas.Tests;

// The badges and check boxes the pages share, executed here rather than asserted against source text.
public sealed class DeployTreeFilterTests
{
    // Only a verdict that asks a person to look ranks as trouble in a collapsed row; confirmed rows, and rows still being asked, do not.
    [Theory]
    [InlineData(maas.Controls.BadgeState.NotProven, true)] // waiting on a hand step or evidence
    [InlineData(maas.Controls.BadgeState.Error, true)] // a bad verdict
    [InlineData(maas.Controls.BadgeState.FailedToConfirm, true)] // asked and no verdict
    [InlineData(maas.Controls.BadgeState.Divergent, true)] // found and different
    [InlineData(maas.Controls.BadgeState.ConfigurationPending, true)] // waiting on a Configure value
    [InlineData(maas.Controls.BadgeState.Confirmed, false)] // confirmed
    [InlineData(maas.Controls.BadgeState.Confirming, false)] // a probe in flight: work, not trouble
    [InlineData(maas.Controls.BadgeState.Unconfirmed, false)] // not yet asked
    public void OnlyAVerdictThatAsksForALookRanksAsTrouble(maas.Controls.BadgeState badge, bool trouble)
        => Assert.Equal(trouble, maas.Controls.BadgeRollup.NeedsAttention(badge));

    // The app's one check box draws its mark from IsChecked alone.
    [Theory]
    [InlineData(true, "\uE73E")]    // checked: a tick
    [InlineData(null, "\uE738")]    // some of what it stands for: a dash
    [InlineData(false, "")]          // unchecked: nothing
    public void A_check_box_marks_checked_with_a_tick_and_some_with_a_dash(bool? isChecked, string glyph)
        => Assert.Equal(glyph, maas.Controls.CheckedRows.Glyph(isChecked));

    // The bar's own box over the rows' check boxes: ticked when all are, empty when none, in between otherwise.
    [Theory]
    [InlineData(new[] { true, true }, true)]      // every row checked
    [InlineData(new[] { false, false }, false)]   // none checked
    [InlineData(new[] { true, false }, null)]     // some checked
    [InlineData(new bool[0], false)]              // no rows at all
    public void A_bar_box_shows_whether_every_row_is_checked(bool[] checks, bool? shown)
        => Assert.Equal(shown, maas.Controls.CheckedRows.AllState(checks));

    // One badge per source, shared by lexicons, benchmark sets and the contest source.
    [Theory]
    [InlineData(false, false, maas.Controls.SourceStep.Download, "1,600 of 2,939 MB", false, maas.Controls.BadgeState.Running, "DOWNLOADING: 1,600 of 2,939 MB")] // a download under way, with its progress
    [InlineData(true, false, maas.Controls.SourceStep.Import, "", false, maas.Controls.BadgeState.Running, "IMPORTING")]                                         // an import just begun
    [InlineData(true, false, maas.Controls.SourceStep.Import, "batch 49 of 88", false, maas.Controls.BadgeState.Running, "IMPORTING: batch 49 of 88")]  // an import under way, with its batch
    [InlineData(true, true, maas.Controls.SourceStep.Stage, "", false, maas.Controls.BadgeState.Running, "STAGING")]  // a set being staged says so, not importing
    [InlineData(false, false, maas.Controls.SourceStep.Download, "downloading", false, maas.Controls.BadgeState.Running, "DOWNLOADING")]                         // the step's own name is not said twice
    [InlineData(true, false, maas.Controls.SourceStep.None, "", true, maas.Controls.BadgeState.Error, "FAILED")]                                                // the last step failed
    [InlineData(true, true, maas.Controls.SourceStep.None, "", false, maas.Controls.BadgeState.Confirmed, "IMPORTED")]                                          // in Data Explorer
    [InlineData(true, false, maas.Controls.SourceStep.None, "", false, maas.Controls.BadgeState.Unconfirmed, "DOWNLOADED, NOT IMPORTED")]                       // on this machine only
    [InlineData(false, false, maas.Controls.SourceStep.None, "", false, maas.Controls.BadgeState.Unconfirmed, "NOT DOWNLOADED")]                                // nowhere yet
    public void A_source_shows_one_badge_for_where_it_stands(bool downloaded, bool imported, maas.Controls.SourceStep running, string progress, bool failed,
        maas.Controls.BadgeState state, string text)
        => Assert.Equal((state, text), maas.Controls.CheckedRows.SourceBadge(downloaded, imported, running, progress, failed));

    // Data Explorer not read yet: the badge says only what this machine holds.
    [Fact]
    public void A_source_whose_import_is_not_read_yet_says_only_that_it_is_downloaded()
        => Assert.Equal((maas.Controls.BadgeState.Unconfirmed, "DOWNLOADED"), maas.Controls.CheckedRows.SourceBadge(true, null, maas.Controls.SourceStep.None, "", false));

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
