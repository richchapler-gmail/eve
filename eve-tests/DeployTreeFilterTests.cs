using System.Collections.Generic;
using System.Linq;
using maas.Deploy;

namespace maas.Tests;

// The Deploy page's filter box and content-sized columns are executed here rather than asserted against source text.
public sealed class DeployTreeFilterTests
{
    // A stand-in for DeployStepRow, which carries Thickness and Brush and cannot be linked.
    private sealed class Row(string resourceType, string name, string dependents = "", string comments = "")
        : IFilterableRow<Row>
    {
        public string ResourceType { get; } = resourceType;

        public string Name { get; } = name;

        public List<Row> Children { get; } = [];

        public IEnumerable<string> SearchableFields => [ResourceType, Name, dependents, comments];

        public IEnumerable<Row> FilterChildren => Children;

        public Row With(params Row[] children)
        {
            Children.AddRange(children);
            return this;
        }

        public override string ToString() => Name;
    }

    private static Row[] Tree()
    {
        var table = new Row("Data Explorer Table", "Transcripts", comments: "confirmed 01:48:20");
        var database = new Row("Data Explorer Database", "eve-database").With(table);
        var cluster = new Row("Data Explorer Cluster", "evecluster", dependents: "Data Explorer Database").With(database);
        var functionApp = new Row("Function App", "evefunctionapp", comments: "last deploy");
        var group = new Row("Resource Group", "eve").With(cluster, functionApp);

        return [group];
    }

    // ---- the filter ------------------------------------------------------------------------------

    // A filtered tree is still a tree: the matched row is four levels down, so returning it alone
    // would put a row at indent four under nothing at all. Its siblings' branches are not kept.
    [Fact]
    public void AMatchBringsItsAncestorsWithIt()
    {
        var kept = DeployRowFilter.Apply(Tree(), "transcripts");

        Assert.Equal(["eve", "evecluster", "eve-database", "Transcripts"], kept.Select(row => row.Name));
    }

    // THE OTHER DIRECTION IS NOT DONE, DELIBERATELY. Matching the root and showing everything under
    // it turns one hit into the whole list and buries what was asked for.
    [Fact]
    public void AMatchDoesNotDragItsChildrenAlong()
    {
        var kept = DeployRowFilter.Apply(Tree(), "Resource Group");

        Assert.Equal(["eve"], kept.Select(row => row.Name));
    }

    // An empty filter shows every row in its order, so clearing the box puts Deploy back as it was.
    [Fact]
    public void AnEmptyTermIsTheWholeTreeInTheOriginalOrder()
    {
        var kept = DeployRowFilter.Apply(Tree(), "");

        Assert.Equal(
            ["eve", "evecluster", "eve-database", "Transcripts", "evefunctionapp"],
            kept.Select(row => row.Name));
    }

    // Clearing the box restores the tree, and it has to restore it EXACTLY - same rows, same order -
    // or clearing a filter is a state change rather than an undo.
    [Fact]
    public void ClearingTheBoxRestoresTheSameListAsNeverHavingTypedInIt()
    {
        var tree = Tree();

        var filtered = DeployRowFilter.Apply(tree, "transcripts");
        Assert.NotEqual(5, filtered.Count);

        Assert.Equal(
            DeployRowFilter.Apply(tree, null).Select(row => row.Name),
            DeployRowFilter.Apply(tree, "   ").Select(row => row.Name));
    }

    // All four columns, because a filter that searched only the name would miss the three columns
    // beside it that a person can equally well be scanning for.
    [Theory]
    [InlineData("Data Explorer Table", "Transcripts")] // the title column
    [InlineData("Transcripts", "Transcripts")] // the name column
    [InlineData("Data Explorer Database", "evecluster")] // the dependents column
    [InlineData("01:48:20", "Transcripts")] // the comments column
    public void EveryColumnTheListDrawsIsSearched(string term, string expected)
    {
        Assert.Contains(expected, DeployRowFilter.Apply(Tree(), term).Select(row => row.Name));
    }

    // The filter ignores case and stray spaces, so a pasted name finds its row.
    [Fact]
    public void TheTermIsCaseInsensitiveAndTrimmed()
    {
        Assert.Equal(
            DeployRowFilter.Apply(Tree(), "transcripts").Select(row => row.Name),
            DeployRowFilter.Apply(Tree(), "  TRANSCRIPTS  ").Select(row => row.Name));
    }

    // A term that matches no row shows no rows, rather than falling back to all of them.
    [Fact]
    public void ATermThatMatchesNothingLeavesNothing()
    {
        Assert.Empty(DeployRowFilter.Apply(Tree(), "cosmos"));
    }

    // ---- the column widths -----------------------------------------------------------------------

    private static DeployColumnCell Cell(int depth, string resourceType, string name, string comments = "")
        => new(depth, resourceType, false, name, "", comments);

    // The longest value decides the column's width, rather than a fixed number deciding where it is cut off.
    [Fact]
    public void AColumnGrowsToFitItsLongestValue()
    {
        var layout = new DeployColumnLayout();

        layout.Measure(
            [
                Cell(0, "Data Explorer Event Hub Connection (Logs)", "eve"),
                Cell(0, "Storage", "evestorage"),
            ],
            available: 4000,
            padding: 22);

        double needed = DeployColumnLayout.Estimate(
            "Data Explorer Event Hub Connection (Logs)",
            DeployColumnLayout.ResourceTypeCharacterWidth);

        Assert.True(
            layout.ResourceTypeWidth >= needed,
            $"The column is {layout.ResourceTypeWidth}px and its longest value needs {needed}px, so it is cut off.");
    }

    // The indent is part of the cell, so a deep row needs a wider column than a shallow one with the same text.
    // Asserted against what a row needs rather than the final width, because the leftover is shared out afterwards.
    [Fact]
    public void TheTreeIndentCountsTowardsTheResourceTypeColumn()
    {
        const string longest = "Data Explorer Event Hub Connection (Logs)";

        double shallow = DeployColumnLayout.ResourceTypeNeed(0, longest, false);
        double deep = DeployColumnLayout.ResourceTypeNeed(5, longest, false);

        Assert.Equal(5 * DeployColumnLayout.IndentPerLevel, deep - shallow, 1);

        // And the column really does take the deeper of the two, rather than measuring the text
        // alone and letting the indent push it off the end.
        var layout = new DeployColumnLayout();
        layout.Measure([Cell(5, longest, "eve"), Cell(0, longest, "eve")], 4000, 22);

        Assert.True(layout.ResourceTypeWidth >= deep);
    }

    // The check box stands outside a row's box, so what a row needs beyond its indent is the check box, the box's edge and its type name.
    [Fact]
    public void TheCheckBoxAndTheBoxEdgeStandBeforeTheTypeName()
    {
        const string type = "Data Explorer Cluster";

        double need = DeployColumnLayout.ResourceTypeNeed(0, type, false);

        Assert.Equal(DeployColumnLayout.Estimate(type, DeployColumnLayout.ResourceTypeCharacterWidth), need - DeployColumnLayout.SelectionLeadWidth, 1);
    }

    // A manual row's column is widened by exactly its badge, so the badge never covers the name.
    [Fact]
    public void AManualRowLeavesRoomForItsBadge()
    {
        double plain = DeployColumnLayout.ResourceTypeNeed(0, "Anthropic Admin Key", false);
        double manual = DeployColumnLayout.ResourceTypeNeed(0, "Anthropic Admin Key", true);

        Assert.Equal(DeployColumnLayout.ManualBadgeWidth, manual - plain, 1);
    }

    // Resource Type and Name stop at their content widths; the fixed-width Dependents cell stays
    // narrow and Comments consumes the rest of the row.
    [Fact]
    public void ContentColumnsStayNaturalAndCommentsTakesAllRemainingWidth()
    {
        var layout = new DeployColumnLayout();

        const double available = 2400;
        var cell = Cell(0, "Storage", "eve", "confirmed");
        layout.Measure([cell], available, 22);

        Assert.Equal(
            Math.Max(
                DeployColumnLayout.Estimate(DeployColumnLayout.ResourceTypeHeading, DeployColumnLayout.HeadingCharacterWidth),
                DeployColumnLayout.ResourceTypeNeed(cell.Depth, cell.ResourceType, cell.IsManual)),
            layout.ResourceTypeWidth);
        Assert.Equal(
            Math.Max(
                DeployColumnLayout.Estimate(DeployColumnLayout.NameHeading, DeployColumnLayout.HeadingCharacterWidth),
                DeployColumnLayout.Estimate(cell.Name, DeployColumnLayout.CellCharacterWidth)),
            layout.NameWidth);
        Assert.Equal(
            Math.Max(DeployColumnLayout.DependentsMinimum, DeployColumnLayout.Estimate(DeployColumnLayout.DependentsHeading, DeployColumnLayout.HeadingCharacterWidth)),
            layout.DependentsWidth);
        Assert.Equal(
            available - DeployColumnLayout.FixedWidth(22) - layout.ResourceTypeWidth - layout.NameWidth - layout.DependentsWidth - layout.StatusWidth,
            layout.CommentsWidth);
    }

    // Content columns are not compressed to make the row fit; the horizontal viewer handles overflow.
    [Fact]
    public void ContentColumnsKeepTheirNaturalWidthInANarrowWindow()
    {
        var layout = new DeployColumnLayout();
        var cell = Cell(4, "Data Explorer Event Hub Connection (Logs)", "eve-data-explorer-event-hub-connection");

        layout.Measure([cell], available: 700, padding: 22);

        Assert.Equal(DeployColumnLayout.ResourceTypeNeed(cell.Depth, cell.ResourceType, cell.IsManual), layout.ResourceTypeWidth);
        Assert.Equal(DeployColumnLayout.Estimate(cell.Name, DeployColumnLayout.CellCharacterWidth), layout.NameWidth);
        Assert.Equal(
            Math.Max(DeployColumnLayout.DependentsMinimum, DeployColumnLayout.Estimate(DeployColumnLayout.DependentsHeading, DeployColumnLayout.HeadingCharacterWidth)),
            layout.DependentsWidth);
        Assert.Equal(DeployColumnLayout.CommentsMinimum, layout.CommentsWidth);
    }

    // Wider windows change only Comments, leaving the content-sized columns and fixed checkbox geometry aligned.
    [Fact]
    public void WiderWindowsGiveTheAdditionalSpaceToComments()
    {
        var wide = new DeployColumnLayout();
        var narrow = new DeployColumnLayout();

        DeployColumnCell[] rows =
        [
            Cell(4, "Data Explorer Event Hub Connection (Logs)", "eve-data-explorer-event-hub-connection", "confirmed 01:48:20")
        ];

        wide.Measure(rows, 2400, 22);
        narrow.Measure(rows, 900, 22);

        Assert.Equal(wide.ResourceTypeWidth, narrow.ResourceTypeWidth);
        Assert.Equal(wide.NameWidth, narrow.NameWidth);
        Assert.Equal(wide.DependentsWidth, narrow.DependentsWidth);
        Assert.True(wide.CommentsWidth > narrow.CommentsWidth);
    }

    // A column narrower than the word above it is a column whose HEADING is cut off, which is worse
    // than a cut-off value because a heading is read as a fact rather than as a sample.
    [Fact]
    public void AnEmptyListStillLeavesRoomForTheHeadings()
    {
        var layout = new DeployColumnLayout();

        layout.Measure([], 1600, 22);

        Assert.True(layout.DependentsWidth >= DeployColumnLayout.Estimate(
            DeployColumnLayout.DependentsHeading,
            DeployColumnLayout.HeadingCharacterWidth));

        Assert.True(layout.CommentsWidth >= DeployColumnLayout.Estimate(
            DeployColumnLayout.CommentsHeading,
            DeployColumnLayout.HeadingCharacterWidth));
    }

    // Status is as wide as the widest badge drawn in it, so it stays tight and narrows back when that badge goes.
    [Fact]
    public void TheBadgeColumnsAreAsWideAsTheWidestBadgeShown()
    {
        var layout = new DeployColumnLayout();
        DeployColumnCell Row(string status, bool busy = false)
            => new(0, "Storage", false, "eve", "", "", status, busy);

        layout.Measure([Row("CONFIRMED"), Row("FAILED TO CONFIRM")], 2400, 22);
        Assert.Equal(DeployColumnLayout.BadgeWidth("FAILED TO CONFIRM", false), layout.StatusWidth);

        layout.Measure([Row("CONFIRMED"), Row("RUNNING", busy: true)], 2400, 22);
        Assert.Equal(Math.Max(DeployColumnLayout.BadgeWidth("CONFIRMED", false), DeployColumnLayout.BadgeWidth("RUNNING", true)), layout.StatusWidth);
        Assert.True(DeployColumnLayout.BadgeWidth("RUNNING", true) > DeployColumnLayout.BadgeWidth("RUNNING", false));
    }

    // The detail spans every column at a fixed width, so a long evidence line wraps rather than pushing Status and the checkbox off the right edge.
    [Fact]
    public void RowDetailIsAsWideAsEveryColumn()
    {
        var layout = new DeployColumnLayout();

        layout.Measure([new DeployColumnCell(0, "App Registration (eve)", false, "eveappregistration", "3", "a long comment")], 1600, 22);

        Assert.Equal(
            1600 - 22,
            layout.DetailWidth,
            precision: 0);
    }

    // Before the first layout pass the answer is the heading width rather than zero, so the list does not read as failed to load.
    [Fact]
    public void AnUnlaidOutListStillHasWidths()
    {
        var layout = new DeployColumnLayout();

        layout.Measure([Cell(0, "Storage", "evestorage")], available: 0, padding: 22);

        Assert.True(layout.ResourceTypeWidth >= DeployColumnLayout.Estimate(
            DeployColumnLayout.ResourceTypeHeading,
            DeployColumnLayout.HeadingCharacterWidth));
        Assert.True(layout.NameWidth >= DeployColumnLayout.Estimate(
            DeployColumnLayout.NameHeading,
            DeployColumnLayout.HeadingCharacterWidth));
    }

    // ---- the comments the column holds -----------------------------------------------------------

    // A status must fit the Comments column at its floor; only the exception report may be long.
    [Fact]
    public void EveryCommentButTheExceptionFitsTheColumnAtItsFloor()
    {
        foreach (string value in DeployProvenance.EveryValue.Where(v => !v.StartsWith("deployment ", System.StringComparison.Ordinal)))
        {
            double needed = DeployColumnLayout.Estimate(value, DeployColumnLayout.CellCharacterWidth);

            Assert.True(
                needed <= DeployColumnLayout.CommentsMinimum,
                $"'{value}' needs {needed}px and the Comments column's floor is {DeployColumnLayout.CommentsMinimum}px.");
        }
    }

    // ---- expanding and collapsing, mirrors and the summary badge ----------------------------------------------------

    private sealed class TreeRow(string name)
    {
        public string Name { get; } = name;
        public List<TreeRow> Children { get; } = [];
        public List<TreeRow> Mirrors { get; } = [];
        public bool Open { get; init; }
    }

    private static (TreeRow Root, TreeRow Cluster, TreeRow Hub, TreeRow Table) Tree(bool rootOpen, bool clusterOpen, bool hubOpen)
    {
        var table = new TreeRow("Transcripts");
        var cluster = new TreeRow("Cluster") { Open = clusterOpen };
        var hub = new TreeRow("Hub") { Open = hubOpen };
        var root = new TreeRow("Resource Group") { Open = rootOpen };
        cluster.Children.Add(table);
        hub.Mirrors.Add(table);
        root.Children.AddRange([cluster, hub]);
        return (root, cluster, hub, table);
    }

    private static IReadOnlyList<(TreeRow Row, int Depth, bool IsMirror)> Draw(TreeRow root, string? term = null)
        => DeployTreeCollapse.Flatten([root], row => row.Children, row => row.Mirrors, row => row.Open,
            term is null ? null : row => row.Name.Contains(term, StringComparison.OrdinalIgnoreCase));

    // A row is drawn under its own parent and mirrored under every other row it needs, once each, and only under open rows.
    [Theory]
    [InlineData(true, true, true, 2, "both parents open: home and mirror")]
    [InlineData(true, true, false, 1, "only its home open")]
    [InlineData(true, false, true, 1, "only the mirror's parent open")]
    [InlineData(false, true, true, 0, "the resource group collapsed")]
    public void ARowIsDrawnUnderEveryOpenRowItNeeds(bool rootOpen, bool clusterOpen, bool hubOpen, int drawnTimes, string equivalenceClass)
    {
        var (root, _, _, table) = Tree(rootOpen, clusterOpen, hubOpen);
        Assert.True(Draw(root).Count(entry => entry.Row == table) == drawnTimes, equivalenceClass);
    }

    // A row at the top of the tree shows no repeats beneath it; a row under it still does.
    [Theory]
    [InlineData(false, 0, "a row at the top of the tree")]
    [InlineData(true, 1, "a row with a parent")]
    public void OnlyARowBelowTheTopShowsItsRepeats(bool hasParent, int shown, string equivalenceClass)
        => Assert.True(DeployTreeCollapse.MirrorsShown<string>(hasParent ? "parent" : null, ["repeat"]).Count == shown, equivalenceClass);

    // The mirror is marked as one, so it can be drawn lighter and never collapses.
    [Fact]
    public void TheMirrorIsMarkedAndItsHomeIsNot()
    {
        var (root, _, _, table) = Tree(true, true, true);
        var drawn = Draw(root).Where(entry => entry.Row == table).ToArray();

        Assert.Single(drawn, entry => entry.IsMirror);
        Assert.Single(drawn, entry => !entry.IsMirror);
    }

    // A filter opens every row and keeps one when it, a row under it or one of its mirrors matches.
    [Fact]
    public void AFilterFindsAMatchUnderCollapsedRowsAndInMirrors()
    {
        var (root, cluster, hub, table) = Tree(false, false, false);
        var drawn = Draw(root, "transcripts").Select(entry => entry.Row).ToArray();

        Assert.Contains(cluster, drawn);
        Assert.Contains(hub, drawn);
        Assert.Equal(2, drawn.Count(row => row == table));
    }

    // The tree's depths, as DeployStepRow.Depth would hold them: the resource group, its resources, and a table under one of them.
    private static readonly Dictionary<string, int> TreeDepths = new() { ["Resource Group"] = 0, ["Cluster"] = 1, ["Hub"] = 1, ["Transcripts"] = 2 };

    private static IReadOnlyList<(TreeRow Row, int Depth, bool IsMirror)> Draw(TreeRow root, DeployTreeCollapseChoices choices)
        => DeployTreeCollapse.Flatten([root], row => row.Children, row => row.Mirrors,
            row => choices.AreChildrenShown(row.Name, TreeDepths[row.Name]), null);

    private static readonly string[] TreeRowNames = ["Resource Group", "Cluster", "Hub", "Transcripts"];

    // The tab opens on its primary rows: a root is open, so the resources directly under the resource group show, and every row deeper starts collapsed.
    [Theory]
    [InlineData("Resource Group", 0, true, true, "the resource group: open and drawn")]
    [InlineData("Cluster", 1, false, true, "a resource in the resource group: drawn, its tables collapsed")]
    [InlineData("Transcripts", 2, false, false, "a table two levels down: hidden under its collapsed resource")]
    public void TheTreeOpensOnItsPrimaryRows(string name, int depth, bool open, bool drawn, string equivalenceClass)
    {
        var choices = new DeployTreeCollapseChoices();
        var (root, _, _, _) = Tree(false, false, false);

        Assert.True(choices.AreChildrenShown(name, depth) == open, equivalenceClass);
        Assert.True(Draw(root, choices).Any(entry => entry.Row.Name == name && entry.Depth == depth && !entry.IsMirror) == drawn, equivalenceClass);
    }

    // A mirror under a resource is collapsed with it, so the greyed repeat appearances start hidden like the resource's own rows.
    [Fact]
    public void AMirrorStartsHiddenUnderItsCollapsedHost()
    {
        var (root, _, _, table) = Tree(false, false, false);

        Assert.DoesNotContain(Draw(root, new DeployTreeCollapseChoices()), entry => entry.Row == table);
    }

    // A reseed builds new rows; what the person chose is kept by step id, so a resource they opened stays open while its collapsed siblings stay collapsed.
    [Fact]
    public void ARowThePersonOpenedStaysOpenAcrossAReseed()
    {
        var choices = new DeployTreeCollapseChoices();
        choices.Choose("Cluster", true);

        var (root, cluster, hub, table) = Tree(true, true, true);
        var drawn = Draw(root, choices);

        Assert.True(choices.AreChildrenShown("Cluster", 1));
        Assert.False(choices.AreChildrenShown("Hub", 1));
        Assert.Contains(drawn, entry => entry.Row == cluster);
        Assert.Contains(drawn, entry => entry.Row == hub);
        Assert.Single(drawn, entry => entry.Row == table && !entry.IsMirror);
        Assert.DoesNotContain(drawn, entry => entry.Row == table && entry.IsMirror);
    }

    // A repeat is drawn as a ghost line under every open row it is repeated under, so a row's children count and what opening it draws agree.
    [Fact]
    public void ARepeatIsDrawnUnderEveryOpenHost()
    {
        var (root, _, _, table) = Tree(true, true, true);

        var drawn = DeployTreeCollapse.Flatten([root], row => row.Children, row => row.Mirrors, row => row.Open, null);

        Assert.Single(drawn, entry => entry.Row == table && entry.IsMirror);
        Assert.Single(drawn, entry => entry.Row == table && !entry.IsMirror);
    }

    // A parent shows the worst state beneath it, by the one rule Deploy and Trials share, so it cannot read CONFIRMED while a child is in trouble or still running.
    [Theory]
    [InlineData(maas.Controls.BadgeState.Confirmed, new[] { maas.Controls.BadgeState.Confirmed }, maas.Controls.BadgeState.Confirmed, 0)] // nothing beneath is busy: its own state
    [InlineData(maas.Controls.BadgeState.Confirmed, new[] { maas.Controls.BadgeState.Running, maas.Controls.BadgeState.Pending, maas.Controls.BadgeState.Running }, maas.Controls.BadgeState.Running, 2)] // running outranks pending, counted
    [InlineData(maas.Controls.BadgeState.Confirmed, new[] { maas.Controls.BadgeState.Pending, maas.Controls.BadgeState.Confirmed }, maas.Controls.BadgeState.Running, 1)] // part done and part waiting is under way, counting the rows still waiting
    [InlineData(maas.Controls.BadgeState.Pending, new[] { maas.Controls.BadgeState.Pending }, maas.Controls.BadgeState.Pending, 2)] // all waiting and none done is waiting
    [InlineData(maas.Controls.BadgeState.Running, new[] { maas.Controls.BadgeState.Pending }, maas.Controls.BadgeState.Running, 1)] // the row's own work outranks what waits beneath it, and counts itself
    [InlineData(maas.Controls.BadgeState.Running, new[] { maas.Controls.BadgeState.Running, maas.Controls.BadgeState.Running }, maas.Controls.BadgeState.Running, 3)] // a running row and its running children are counted together
    [InlineData(maas.Controls.BadgeState.Confirmed, new[] { maas.Controls.BadgeState.Running, maas.Controls.BadgeState.NotProven }, maas.Controls.BadgeState.NotProven, 1)] // trouble beneath outranks work in flight, since nothing opens to show it
    [InlineData(maas.Controls.BadgeState.Confirmed, new[] { maas.Controls.BadgeState.Error, maas.Controls.BadgeState.Confirmed }, maas.Controls.BadgeState.Error, 1)] // a settled collapsed row with an error beneath reads ERROR, not CONFIRMED
    public void AParentShowsTheBusiestStateBeneathIt(maas.Controls.BadgeState own, maas.Controls.BadgeState[] beneath, maas.Controls.BadgeState shown, int count)
    {
        Assert.Equal((shown, count), maas.Controls.BadgeRollup.Read(own, beneath));
        Assert.Equal("RUNNING · 2", DeployTreeCollapse.CollapsedBadgeText("RUNNING", 2));
    }

    // A collapsed row shows every state beneath it, busiest first, so running, waiting and confirmed rows are all counted.
    [Fact]
    public void ACollapsedRowCountsEachBusyStateBeneathIt()
    {
        var counts = DeployTreeCollapse.CollapsedCounts(maas.Controls.BadgeState.Running,
            [maas.Controls.BadgeState.Pending, maas.Controls.BadgeState.Confirmed, maas.Controls.BadgeState.Pending, maas.Controls.BadgeState.Running]);

        Assert.Equal(new[] { (maas.Controls.BadgeState.Running, 2), (maas.Controls.BadgeState.Pending, 2), (maas.Controls.BadgeState.Confirmed, 1) }, counts);
        Assert.Equal("RUNNING: 1 · PENDING: 1 · CONFIRMED: 7", DeployTreeCollapse.CollapsedCountsText([("RUNNING", 1), ("PENDING", 1), ("CONFIRMED", 7)]));
        Assert.Empty(DeployTreeCollapse.CollapsedCounts(maas.Controls.BadgeState.Confirmed, [maas.Controls.BadgeState.Confirmed]));
    }

    // Opening a row two levels down shows its own children and stops there: their children stay collapsed until each is expanded.
    [Fact]
    public void OpeningARowShowsOnlyItsOwnChildrenAtEveryLevel()
    {
        var version = new TreeRow("Secret version");
        var secret = new TreeRow("Secret");
        var vault = new TreeRow("Key Vault");
        var group = new TreeRow("Resource Group");
        secret.Children.Add(version);
        vault.Children.Add(secret);
        group.Children.Add(vault);
        var depths = new Dictionary<string, int> { ["Resource Group"] = 0, ["Key Vault"] = 1, ["Secret"] = 2, ["Secret version"] = 3 };
        var choices = new DeployTreeCollapseChoices();
        choices.Choose("Key Vault", true);

        var drawn = DeployTreeCollapse.Flatten([group], row => row.Children, row => row.Mirrors, row => choices.AreChildrenShown(row.Name, depths[row.Name]), null)
            .Select(entry => entry.Row.Name)
            .ToArray();

        Assert.Equal(new[] { "Resource Group", "Key Vault", "Secret" }, drawn);
    }

    // The filter searches repeats too: a match that is a repeat is drawn under its second parent as well as at home.
    [Fact]
    public void AFilterDrawsAMatchingRepeatUnderItsSecondParent()
    {
        var (root, _, hub, table) = Tree(false, false, false);
        Func<TreeRow, bool> matches = row => row.Name.Contains("transcripts", StringComparison.OrdinalIgnoreCase);

        var drawn = DeployTreeCollapse.Flatten([root], row => row.Children, row => row.Mirrors, row => row.Open, matches);

        Assert.Single(drawn, entry => entry.Row == table && !entry.IsMirror);
        Assert.Single(drawn, entry => entry.Row == table && entry.IsMirror);
        Assert.Contains(drawn, entry => entry.Row == hub);
    }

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

    // Every row waiting on a Configure value wears the one fixed badge; a row waiting on something else keeps its own.
    [Theory]
    [InlineData(DeployStepState.ConfigurationPending, false, maas.Controls.BadgeState.ConfigurationPending, "waiting on a Configure value")]
    [InlineData(DeployStepState.NotProven, false, maas.Controls.BadgeState.NotProven, "waiting on a hand step or on evidence")]
    [InlineData(DeployStepState.Pending, false, maas.Controls.BadgeState.Pending, "queued in this run")]
    [InlineData(DeployStepState.Running, false, maas.Controls.BadgeState.Running, "deploying now")]
    [InlineData(DeployStepState.Confirmed, false, maas.Controls.BadgeState.Confirmed, "confirmed")]
    [InlineData(DeployStepState.FailedToConfirm, false, maas.Controls.BadgeState.FailedToConfirm, "asked and no verdict")]
    [InlineData(DeployStepState.Divergent, false, maas.Controls.BadgeState.Divergent, "found and different")]
    [InlineData(DeployStepState.Error, false, maas.Controls.BadgeState.Error, "a bad verdict")]
    [InlineData(DeployStepState.Unconfirmed, false, maas.Controls.BadgeState.Unconfirmed, "nothing established")]
    [InlineData(DeployStepState.ConfigurationPending, true, maas.Controls.BadgeState.Confirming, "a check in flight covers a Configure wait")]
    public void EachRowStateWearsItsBadge(DeployStepState state, bool checking, maas.Controls.BadgeState badge, string equivalenceClass)
        => Assert.True(DeployRowDisplay.Badge(state, checking) == badge, equivalenceClass);

    // A row is mirrored under a row it needs only when it is not already drawn beneath it, so needing an ancestor adds nothing.
    private sealed class PlacedRow(string id, PlacedRow? parent)
    {
        public string Id { get; } = id;
        public PlacedRow? Parent { get; } = parent;
    }

    // A row is mirrored under a row it depends on only when it is not already beneath it, so the tree never shows a row twice in one branch.
    [Theory]
    [InlineData("resource-group", false, "the resource group, an ancestor two levels up")]
    [InlineData("data-factory", false, "the tree parent")]
    [InlineData("key-vault", true, "a row in another branch")]
    public void ARowIsMirroredOnlyUnderRowsItIsNotAlreadyBeneath(string needed, bool mirrored, string equivalenceClass)
    {
        var group = new PlacedRow("resource-group", null);
        var factory = new PlacedRow("data-factory", group);
        var vault = new PlacedRow("key-vault", group);
        var grant = new PlacedRow("role-assignment-data-factory-resource-group", factory);
        PlacedRow[] rows = [group, factory, vault, grant];
        var directory = new Dictionary<string, IReadOnlyList<string>>
        {
            [grant.Id] = [factory.Id, needed]
        };

        var mirrors = DeployTreeCollapse.Mirrors(rows, row => row.Id, row => row.Parent, directory);
        var host = rows.Single(row => row.Id == needed);

        Assert.True(mirrors[host].Contains(grant) == mirrored, equivalenceClass);
    }

    // The row the screenshot showed: needing its factory and the resource group, it is drawn once, under the factory, and nowhere at the resource group's level.
    [Fact]
    public void TheDataFactoryResourceGroupGrantIsDrawnUnderItsFactoryOnly()
    {
        var group = new TreeRow("Resource Group") { Open = true };
        var factory = new TreeRow("Data Factory") { Open = true };
        var grant = new TreeRow("Role Assignment Resource Group");
        group.Children.Add(factory);
        factory.Children.Add(grant);
        var parents = new Dictionary<TreeRow, TreeRow?> { [group] = null, [factory] = group, [grant] = factory };
        TreeRow[] rows = [group, factory, grant];
        var directory = new Dictionary<string, IReadOnlyList<string>> { [grant.Name] = [factory.Name, group.Name] };

        foreach (var (host, mirrored) in DeployTreeCollapse.Mirrors(rows, row => row.Name, row => parents[row], directory))
            host.Mirrors.AddRange(mirrored);

        var drawn = Draw(group).Where(entry => entry.Row == grant).ToArray();

        Assert.Equal(new[] { (grant, 2, false) }, drawn);
    }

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
