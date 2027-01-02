using System.Collections.Generic;
using maas.Data;
using maas.Providers;
using maas.Deploy;
using Xunit;

namespace maas.Tests;

// Exercises Configure settings and the observable group labels through their runtime models.
public sealed class ConfigureTabTests
{

    // A Central time says CDT or CST by its date, so a time read from Logs is never an hour off.
    [Fact]
    public void CentralDisplayTimeShowsTheShortDaylightOrStandardName()
    {
        Assert.Equal(
            "2024-06-22 14:49:00 CDT",
            DisplayTimeZoneSettings.Format(DateTimeOffset.Parse("2024-06-22T19:49:00Z"), "America/Chicago", "yyyy-MM-dd HH:mm:ss"));

        Assert.Equal(
            "2024-12-22 13:49:00 CST",
            DisplayTimeZoneSettings.Format(DateTimeOffset.Parse("2024-12-22T19:49:00Z"), "America/Chicago", "yyyy-MM-dd HH:mm:ss"));
    }

    private static DeployNaming NothingDeclared()
        => new(null, null, null, null, null);

    // "tonight" is a wall clock, not an instant, and Analyze cannot read the speaker's zone off its own clock, so the zone is sent with each turn.

    // NEVER GUESS. A caller with no zone says so in words rather than reading UTC and analyzing
    // "tonight" against a clock the speaker is not living on.
    [Fact]
    public void AnUnconfiguredZoneHasWordsRatherThanAFallback()
    {
        Assert.Contains("not configured", SpeakerTimeZoneSettings.NotConfigured, StringComparison.Ordinal);
        Assert.False(SpeakerTimeZoneSettings.IsAllowed(SpeakerTimeZoneSettings.NotConfigured));

        Assert.True(SpeakerTimeZoneSettings.IsAllowed(SpeakerTimeZoneSettings.Fallback));
        Assert.True(SpeakerTimeZoneSettings.IsAllowed(SpeakerTimeZoneSettings.FromThisComputer()));
        Assert.False(SpeakerTimeZoneSettings.IsAllowed(null));
        Assert.False(SpeakerTimeZoneSettings.IsAllowed(""));
    }

    // The dropdown is built from the machine's own zone table, so a zone Data Explorer would refuse cannot
    // be offered, and the stored value is folded in so it stays selected rather than silently changing.
    [Fact]
    public void TheTimeZoneChoicesHoldUtcAndWhateverIsAlreadyStored()
    {
        var choices = SpeakerTimeZoneSettings.Choices();

        Assert.Contains(SpeakerTimeZoneSettings.Fallback, choices);
        Assert.Contains("America/Denver", choices);
        Assert.All(choices, zone => Assert.True(SpeakerTimeZoneSettings.IsAllowed(zone)));

        // Sorted, because a person looks for their zone by name in a list of six hundred.
        Assert.Equal(choices.OrderBy(zone => zone, StringComparer.Ordinal).ToList(), choices.ToList());

        // No duplicates: Windows maps several of its own ids onto one IANA zone.
        Assert.Equal(choices.Distinct(StringComparer.Ordinal).Count(), choices.Count);
    }

    // A saved zone this machine does not list is still offered, so opening Configure never changes it.
    [Fact]
    public void AStoredZoneThatIsNotInTheMachinesTableIsStillSelectable()
    {
        // A zone this machine's table does not name is still a zone Data Explorer knows. Dropping it
        // would move the setting without anyone choosing to.
        const string stored = "Antarctica/Troll";

        var withIt = SpeakerTimeZoneSettings.Choices(stored);

        Assert.Contains(stored, withIt);
        Assert.Contains(SpeakerTimeZoneSettings.Fallback, withIt);
    }

    // ---- Models: model rates ------------------------------------------------------------------------

    private static CatalogModel Sonnet()
        => DeployManifest.Catalog().Newest(DeployManifest.Catalog().DefaultFamily);

    private static readonly DateTimeOffset Edited = new(2026, 10, 19, 14, 30, 45, TimeSpan.Zero);

    // A price is a non-negative decimal in any culture, so a comma or a minus cannot store a wrong rate.
    [Theory]
    [InlineData("2.5", true, "2.5")] // an ordinary decimal price
    [InlineData(" 0.125 ", true, "0.125")] // surrounding space is trimmed, as every Configure box trims
    [InlineData("0", true, "0")] // zero is a price, the free tier of nothing, and is not refused
    [InlineData("-1", false, "")] // a negative price would make a call earn money
    [InlineData("two", false, "")] // not a number at all
    [InlineData("2,5", false, "")] // a comma decimal, refused because the setting is read invariantly
    [InlineData("", false, "")] // an empty box is not a price, and there is no "no price" state
    public void AModelRatePriceIsANonNegativeInvariantDecimal(string raw, bool accepted, string saved)
    {
        string? refusal = ModelRateSettings.RefusalForPrice(raw, "Claude Sonnet 5 input", out decimal price);

        Assert.Equal(accepted, refusal is null);
        Assert.Equal(saved, accepted ? ModelRateSettings.Text(price) : string.Empty);
    }

    // A saved rate that cannot be read falls back to the list price and says so, so Cost never prices at zero.
    [Theory]
    [InlineData(null, false)] // nothing stored: the model was never edited, which is not a problem
    [InlineData("1;2;3", true)] // too few parts to be four prices and a time
    [InlineData("1;2;-3;4;2026-10-19T14:30:45Z", true)] // a negative price stored by hand
    [InlineData("1;2;3;4;yesterday", true)] // a time that does not parse
    public void AStoredModelRateThatDoesNotReadIsTheListPrice(string? stored, bool reportsProblem)
    {
        var setting = ModelRateSettings.Read(Sonnet(), stored);

        Assert.Equal(Sonnet().ListPrices, setting.Prices);
        Assert.Equal(Sonnet().EffectiveFrom, setting.LastUpdated);
        Assert.False(setting.IsEdited);
        Assert.Equal(reportsProblem, setting.Problem is not null);
    }

    // A saved rate reads back with its prices and its date, so an edit survives a restart.
    [Fact]
    public void AStoredModelRateRoundTripsItsPricesAndLastUpdated()
    {
        var prices = new ModelRatePrices(2.25m, 2.8m, 0.2m, 11m);

        var setting = ModelRateSettings.Read(Sonnet(), ModelRateSettings.Format(prices, Edited));

        Assert.Equal((prices, Edited, true, (string?)null), (setting.Prices, setting.LastUpdated, setting.IsEdited, setting.Problem));
    }

    // Last updated means "the price changed": retyping the same price keeps the old stamp, a new price stamps now to the second in UTC.
    [Theory]
    [InlineData("2.0", false)] // the list price retyped with a different spelling of the same value
    [InlineData("2.5", true)] // a different input price
    public void EditingAModelRateStampsLastUpdatedOnlyWhenThePriceChanges(string raw, bool stamps)
    {
        var current = ModelRateSettings.Default(Sonnet());
        Assert.Null(ModelRateSettings.RefusalForPrice(raw, "input", out decimal price));
        var now = new DateTimeOffset(2026, 10, 19, 9, 30, 45, 678, TimeSpan.FromHours(-5));

        var next = ModelRateSettings.Stamp(current, ModelRatePart.Input, price, now);

        Assert.Equal(stamps ? new DateTimeOffset(2026, 10, 19, 14, 30, 45, TimeSpan.Zero) : current.LastUpdated, next.LastUpdated);
        Assert.Equal(stamps, next.IsEdited);
        Assert.Equal(price, next.Prices.InputPerMillion);
        Assert.Equal(current.Prices.OutputPerMillion, next.Prices.OutputPerMillion);
    }

    // Details carries every minutia the four boxes cannot: where the price came from, its source and date, the reason, and each term the table cannot express.
    [Fact]
    public void ACostsCardsDetailsCarryTheSourceTheReasonAndEveryUnpricedTerm()
    {
        var setting = ModelRateSettings.Default(Sonnet());

        var details = ModelRateCards.Details(setting);

        Assert.Equal(4 + Sonnet().NotExpressed.Count, details.Count);
        Assert.Contains(details, line => line.Contains(Sonnet().Source, StringComparison.Ordinal));
        Assert.Contains(details, line => line.Contains(Sonnet().Reason, StringComparison.Ordinal));
        Assert.All(Sonnet().NotExpressed, note => Assert.Contains("Not in the table: " + note, details));
    }

    private static ModelRateSetting Priced(string name, decimal output, decimal input)
        => ModelRateSettings.Default(Sonnet() with { Model = name, DisplayName = name }) with { Prices = new ModelRatePrices(input, 0m, 0m, output) };

    // A group id that names no group opens the overview, rather than a blank page.
    [Theory]
    [InlineData("models", "models")] // a group that exists is the group that opens
    [InlineData("substance", "overview")] // a retired group's id falls back rather than showing an empty pane
    [InlineData(null, "overview")] // no id at all, as from a button without a Tag
    public void AGroupIdThatNamesNoGroupOpensTheOverview(string? asked, string expected)
        => Assert.Equal(expected, ConfigureGroups.Opening(asked));

    // The pills wrap and pack, because fifty entries as rows would run four screens and push the
    // threshold, the reason box and Save off screen.
    [Fact]
    public void PillsFillALineAndThenStartTheNext()
    {
        var items = new List<(double Width, double Height)>
        {
            (40, 22), (40, 22), (40, 22), (40, 22),
        };

        // 100 wide with a 6 gap fits two pills to a line: 40 + 6 + 40 = 86, and a third would need 132.
        var wrapped = WrapLayout.Arrange(items, available: 100, columnGap: 6, rowGap: 6);

        Assert.Equal(4, wrapped.Items.Count);
        Assert.Equal(new[] { 0d, 46d, 0d, 46d }, wrapped.Items.Select(item => item.X));
        Assert.Equal(new[] { 0d, 0d, 28d, 28d }, wrapped.Items.Select(item => item.Y));

        // Two lines of 22 with one 6 gap between them.
        Assert.Equal(50, wrapped.Height);
        Assert.Equal(86, wrapped.Width);
    }

    // A pill wider than the line gets a line of its own, so it is never drawn over its neighbours.
    [Fact]
    public void APillWiderThanTheLineGetsTheLineToItself()
    {
        var items = new List<(double Width, double Height)>
        {
            (40, 22), (300, 22), (40, 22),
        };

        var wrapped = WrapLayout.Arrange(items, available: 100, columnGap: 6, rowGap: 6);

        // "have a good day for a while yet" is the entry most needing to be readable and deletable, so
        // it takes a line rather than being pushed off the edge.
        Assert.Equal(0, wrapped.Items[0].Y);
        Assert.Equal(28, wrapped.Items[1].Y);
        Assert.Equal(0, wrapped.Items[1].X);
        Assert.Equal(56, wrapped.Items[2].Y);
        Assert.Equal(300, wrapped.Width);
    }

    // Channels' cards go two to a row, each row as tall as its taller card so the pair lines up, and an odd last card sits alone on the left.
    [Theory]
    [InlineData("50,80,60", "0:0:80|108:0:80|0:80:60", 140)]   // a full row then a lone card
    [InlineData("40", "0:0:40", 40)]                           // one card, half the width
    public void ChannelsCardsGoTwoToARow(string heights, string expected, double height)
    {
        var arranged = ColumnLayout.Arrange(heights.Split(',').Select(double.Parse).ToArray(), available: 208, columnGap: 8);

        Assert.Equal(
            (expected, height),
            (string.Join("|", arranged.Items.Select(item => $"{item.X}:{item.Y}:{item.Height}")), arranged.Height));
        Assert.All(arranged.Items, item => Assert.Equal(100, item.Width));
    }

    // Questions' cards go three to a row with a gap between rows; a short last row starts at the left.
    [Theory]
    [InlineData("50,80,60,40", "0:0:80|108:0:80|216:0:80|0:88:40", 128)] // a full row, the gap, then a lone card
    [InlineData("30,20", "0:0:30|108:0:30", 30)]                          // a short first row, no gap above it
    public void QuestionsCardsGoThreeToARow(string heights, string expected, double height)
    {
        var arranged = ColumnLayout.Arrange(heights.Split(',').Select(double.Parse).ToArray(), available: 316, columnGap: 8, columns: 3, rowGap: 8);

        Assert.Equal(
            (expected, height),
            (string.Join("|", arranged.Items.Select(item => $"{item.X}:{item.Y}:{item.Height}")), arranged.Height));
        Assert.All(arranged.Items, item => Assert.Equal(100, item.Width));
    }

    // The one bar: actions from the left edge, filters to the right edge, a collapsed item leaves no gap, and filters give way to buttons.
    [Theory]
    [InlineData("60L,60L,100R", 400, "0|68|300", 252)]   // buttons left, the filter flush right
    [InlineData("60L,0L,60L,100R", 400, "0|0|68|300", 252)] // a collapsed Cancel leaves no gap between Run and Re-Run
    [InlineData("100R,80R", 400, "212|320", 188)]        // filters alone, together at the right, in markup order
    [InlineData("200L,200R", 300, "0|224", 424)]          // too narrow: the filter is pushed past the edge, never over a button
    public void ThePageBarPutsButtonsLeftAndFiltersRight(string items, double available, string expected, double width)
    {
        var parsed = items.Split(',').Select(item => (double.Parse(item[..^1]), item[^1] == 'R')).ToList();

        var arranged = PageBarLayout.Arrange(parsed, available, spacing: 8, groupGap: 24);

        Assert.Equal((expected, width), (string.Join("|", arranged.X), arranged.Width));
    }

    // An empty list of pills takes no room.
    [Fact]
    public void AnEmptyListTakesNoRoom()
    {
        var wrapped = WrapLayout.Arrange(new List<(double, double)>(), available: 100, columnGap: 6, rowGap: 6);

        Assert.Empty(wrapped.Items);
        Assert.Equal(0, wrapped.Width);
        Assert.Equal(0, wrapped.Height);
    }

    private static RecallSimilarity.Version LiveAt(double threshold) => new(threshold, null, "seed", "seed");

    // The similarity threshold saves only a new value with a reason, so every change has a why in its history.
    [Theory]
    [InlineData("0.62", "tighter", 0.5, null)] // a new value inside the range saves
    [InlineData("0", "everything", 0.5, null)] // the lower end of the range saves
    [InlineData("1", "only identical", 0.5, null)] // the upper end of the range saves
    [InlineData("0.62", "  ", 0.5, HeuristicEdit.ReasonRequired)] // no reason, whatever the value
    [InlineData("0.5", "again", 0.5, "Nothing was saved: this is the threshold that is already live.")] // the live value again saves nothing
    public void TheRecallThresholdSavesOnlyAReasonedNewValue(string typed, string reason, double live, string? expected)
        => Assert.Equal(expected, RecallSimilarity.Problem(typed, reason, LiveAt(live), out _));

    // A threshold that is not a similarity between 0 and 1 is refused.
    [Theory]
    [InlineData("close")] // not a number
    [InlineData("-0.1")] // below the range, where cosine similarity means unlike
    [InlineData("1.5")] // above the range, which no similarity reaches
    public void TheRecallThresholdRefusesWhatIsNotASimilarity(string typed)
        => Assert.NotNull(RecallSimilarity.Problem(typed, "a reason", LiveAt(0.5), out _));

    // Packed Turns saves only a count in range with a reason.
    [Theory]
    [InlineData("3", "fewer", null)] // a count inside the range saves
    [InlineData("0", "none", "The cap is a count of memories, so it must be from 1 to 20.")] // zero would switch memory off by another name
    [InlineData("five", "words", "\"five\" is not a whole number, so the cap cannot be saved.")] // not a number
    [InlineData("3", " ", HeuristicEdit.ReasonRequired)] // no reason, whatever the value
    public void ThePackedTurnCapSavesOnlyAReasonedCountInRange(string typed, string reason, string? expected)
        => Assert.Equal(expected, RecallPackedTurns.Problem(typed, reason, out _));

    // With the Heuristics page gone, Configure says when each setting was last saved and by whom, or that its default is in force.
    [Fact]
    public void Configure_says_when_each_packing_setting_was_last_saved()
    {
        var at = new DateTimeOffset(2026, 11, 21, 19, 57, 0, TimeSpan.Zero);

        string line = RecallSettingHistory.Line(
            [new("similarity threshold", at, "Alex"), new("turns before each", null, string.Empty)],
            when => when.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal("Last saved: similarity threshold 2026-11-21 19:57 by Alex · turns before each not saved, its default in force", line);
    }

    // Enrich ranks with each setting through the one shared live read, so a change to how a version retires lands once for all of them.
    [Fact]
    public void EnrichReadsEverySettingThroughTheSharedLiveRead()
    {
        string[] ids = [RecallSimilarity.HeuristicId, RecallPackedTurns.HeuristicId];

        foreach (string id in ids)
            Assert.Contains(RecallSetting.LiveThresholdKql(id), PackFunction.SettingsKql);
    }

    // With nothing saved the default is in force, so typing it again changes nothing, and a saved cap is appended as Enrich's Threshold.
    [Fact]
    public void ThePackedTurnCapIsUnchangedAtTheDefaultAndAppendsAsAThreshold()
    {
        Assert.True(RecallPackedTurns.IsUnchanged("3", live: null));
        Assert.False(RecallPackedTurns.IsUnchanged("5", live: null));
        Assert.True(RecallPackedTurns.IsUnchanged("3", new RecallPackedTurns.Version(3, null, "seed", "seed")));
        Assert.Contains("\"recallPackedTurns\"", RecallPackedTurns.AppendCommand(3, "fewer", DateTimeOffset.UnixEpoch));
        Assert.Contains("real(3)", RecallPackedTurns.AppendCommand(3, "fewer", DateTimeOffset.UnixEpoch));
    }

    // A saved threshold appends one Heuristics row with its value, time and reason, so its history is kept rather than overwritten.
    [Fact]
    public void TheRecallThresholdAppendsOneEnrichPackingVersionWithTheValueSaved()
    {
        string command = RecallSimilarity.AppendCommand(0.625, " tighter ", new DateTimeOffset(2026, 10, 16, 12, 0, 0, TimeSpan.Zero));

        Assert.StartsWith($".set-or-append {EveTables.Heuristics}", command, StringComparison.Ordinal);
        Assert.Contains("real(0.625)", command, StringComparison.Ordinal);
        Assert.Contains("datetime(2026-10-16T12:00:00.0000000Z)", command, StringComparison.Ordinal);
        Assert.Contains($"{KustoText.Quote(HeuristicStages.Enrich)}, {KustoText.Quote(AnalyzePurpose.PromptPacking)}", command, StringComparison.Ordinal);
        Assert.Contains(KustoText.Quote("tighter") + ",", command, StringComparison.Ordinal);
    }
}

// The Instructions tab's table: a new instruction is named from its words, and only what is in force is read back.
public sealed class InstructionsTabTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    // A new instruction's id is readable, its first words and the moment it was written, so two written alike never collide.
    [Theory]
    [InlineData("End the answer once it is answered.", "end-the-answer-once-20261024120000")] // its first four words, then the moment it was written
    [InlineData("!!! ???", "instruction-20261024120000")]                                     // words with nothing to name it by
    public void ANewInstructionIsNamedFromItsWords(string text, string id)
        => Assert.Equal(id, InstructionTable.NewId(text, Now));

    // set_instruction adds an instruction named from its words, changes one by its id, deletes one by its id, and refuses a change with no words.
    [Theory]
    [InlineData("""{"text":"End the answer once it is answered."}""", "end-the-answer-once-20261024120000", false, null)] // a new one, named from its words
    [InlineData("""{"id":"keep-it-short","text":"Keep it shorter."}""", "keep-it-short", false, null)]                    // one changed by its id
    [InlineData("""{"id":"keep-it-short","retired":true}""", "keep-it-short", true, null)]                                // one deleted by its id
    [InlineData("""{"id":"keep-it-short"}""", null, false, "No words")]                                                  // a change with no words
    public void SetInstructionAddsChangesOrDeletesByItsId(string body, string? id, bool retired, string? refusal)
    {
        var (named, _, isRetired, refused) = ConfigureAnswer.Instruction(System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject(), Now);

        Assert.Equal(id, named);
        Assert.Equal(retired, isRetired);
        if (refusal is null) Assert.Null(refused); else Assert.StartsWith(refusal, refused);
    }

    // An instruction is for everyone or the signed-in person: "me" is that person's user id, "all" is everyone, and left out it keeps what it was for.
    [Theory]
    [InlineData("""{"for":"me"}""", "", "a1b2", "a1b2", "only the person signed in")]
    [InlineData("""{"for":"all"}""", "a1b2", "a1b2", "all", "everyone again")]
    [InlineData("""{}""", "a1b2", "c3d4", "a1b2", "left out, what it was for before")]
    [InlineData("""{}""", "", "c3d4", "all", "a new one with none named is everyone's")]
    [InlineData("""{"for":"me"}""", "", "", "all", "me with nobody signed in is everyone's")]
    [InlineData("""{"for":"workers"}""", "all", "a1b2", "Developers", "the developers together, by the name they had before")]
    [InlineData("""{"for":"testers"}""", "all", "a1b2", "Testers", "the testers together")]
    [InlineData("""{"for":"cost manager"}""", "", "a1b2", "Cost Manager", "one of eve's own by name")]
    [InlineData("""{"for":"DevOps Manager"}""", "", "a1b2", "DevOps Manager", "one spelled its own way keeps it")]
    [InlineData("""{"for":"0A1B2C3D-0000-4000-8000-000000000001"}""", "", "a1b2", "0a1b2c3d-0000-4000-8000-000000000001", "another person, by id")]
    [InlineData("""{"for":"the plumber"}""", "all", "a1b2", null, "a name that is nobody's is refused, not everyone's")]
    public void AnInstructionIsForEveryoneOrTheSignedInPerson(string body, string before, string userId, string? expected, string equivalenceClass)
        => Assert.True(ConfigureAnswer.For(System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject(), userId, before) == expected, equivalenceClass);

    // One of eve's own reads its own instructions and those its kind shares; everyone's say how an answer to a person reads, so they are left out.
    [Theory]
    [InlineData("Developer 2", "shared,second", "a developer, the shared ones and its own")]
    [InlineData("Tester 2", "tried", "a tester, the testers' shared ones and never the developers'")]
    [InlineData("Cost Manager", "cost", "a manager, its own alone")]
    [InlineData("Developers", "shared", "the shared ones alone")]
    public void OneOfEvesOwnReadsItsOwnInstructions(string name, string expected, string equivalenceClass)
    {
        Instruction[] saved = [Rule("roast", "all"), Rule("shared", "Developers"), Rule("tried", "Testers"), Rule("second", "Developer 2"), Rule("first", "Developer 1"), Rule("cost", "Cost Manager")];
        Assert.True(string.Join(",", InstructionTable.For(saved, name).Select(instruction => instruction.Id)) == expected, equivalenceClass);

        static Instruction Rule(string id, string scope) => new(id, 1, Now, "a1b2", id, false, scope);
    }

    // Whom a turn's instruction was for is read from its words as they stood when it was packed, so one passed to somebody else since still says who it was for.
    [Theory]
    [InlineData("You are eve.", 5, "all", "the assistant's name, which nobody wrote as an instruction")]
    [InlineData("Keep  it short.", 5, "all", "everyone's, its spaces drawn together as packing draws them")]
    [InlineData("Roast.", 5, "me", "the person's own, never by its id")]
    [InlineData("Ship it.", 5, "Workers", "one of eve's own, by name")]
    [InlineData("Moved.", 1, "all", "everyone's when it was packed, the person's since")]
    [InlineData("Moved.", 5, "me", "the person's by the time it was packed")]
    [InlineData("Nobody saved this.", 5, "", "words no version has")]
    public void APackedInstructionSaysWhoItWasFor(string words, int packedOnDay, string expected, string equivalenceClass)
    {
        const string person = "0a1b2c3d-0000-4000-8000-000000000001";
        Instruction[] saved = [Rule("Keep it short.", "all", 0), Rule("Roast.", person, 0), Rule("Ship it.", "Workers", 0), Rule("Moved.", "all", 0), Rule("Moved.", person, 2)];

        Assert.True(InstructionTable.WhoseWhenPacked([words], saved, person, Now.AddDays(packedOnDay)).Single() == expected, equivalenceClass);

        static Instruction Rule(string text, string scope, int day) => new(text, 1, Now.AddDays(day), "a1b2", text, false, scope);
    }

    // The instructions packed for a person are everyone's and their own, and an instruction saved before For existed is everyone's.
    [Fact]
    public void APersonIsPackedEveryonesInstructionsAndTheirOwn()
    {
        Assert.Equal("get_instructions() | where isempty(For) or For == 'all' or For == \"a1b2\"", InstructionTable.ForQuery("a1b2"));
        Assert.EndsWith("\"all\"\n]", InstructionTable.AppendCommand(new Instruction("keep-it-short", 1, Now, "a1b2", "Keep it short.", false)).Replace("\r", ""));
        Assert.Contains("\"a1b2\"\n]", InstructionTable.AppendCommand(new Instruction("roast", 2, Now, "a1b2", "Roast.", false, "a1b2")).Replace("\r", ""));
    }

    // Each setting on the page reads the row its own query asked for, and only what recall or a chunker reads is offered.
    [Fact]
    public void EachSettingShowsTheValueItsOwnQueryReads()
    {
        var answered = ConfigureAnswer.SettingQueries.Select((_, index) => (IReadOnlyList<KustoRow>)[SavedThreshold(index + 1)]).ToList();
        string[] queries = [RecallSimilarity.LiveQuery, RecallPackedTurns.LiveQuery,
            RecallRankSetting.BronzePadding.LiveQuery, RecallRankSetting.SilverPaddingBefore.LiveQuery, RecallRankSetting.SilverPaddingAfter.LiveQuery, RecallRankSetting.SilverFollowsBronze.LiveQuery,
            RecallRankSetting.ThroughNodes.LiveQuery, RecallRankSetting.NodeScore.LiveQuery, RecallRankSetting.GoldOnSchedule.LiveQuery, RecallRankSetting.GoldNodesOnSchedule.LiveQuery,
            RecallRankSetting.DroppedLeftOut.LiveQuery, RecallRankSetting.RefusedLeftOut.LiveQuery, RecallRankSetting.PromptKept.LiveQuery, RecallRankSetting.BronzeNodeReadsEve.LiveQuery, RecallRankSetting.BronzeNodesFromPrompt.LiveQuery];

        Assert.Equal(queries, ConfigureAnswer.SettingQueries);
        Assert.Equal([("similarityThreshold", 1), ("mostPacked", 2), ("bronzePadding", 3), ("silverPaddingBefore", 4), ("silverPaddingAfter", 5), ("silverFollowsBronze", 6), ("recallThroughNodes", 7), ("nodeScore", 8), ("goldOnSchedule", 9), ("goldNodesOnSchedule", 10), ("leaveOutDropped", 11), ("leaveOutRefused", 12), ("promptKeptAtOnce", 13), ("bronzeNodeReadsEve", 14), ("bronzeNodesFromPrompt", 15)],
            ConfigureAnswer.Settings(answered).Select(setting => (setting.Key, setting.Value)));
    }

    // Whatever is only on or off says so in the answer, so the page never guesses it from the numbers.
    [Fact]
    public void EverySettingThatIsOnlyOnOrOffIsSetByASwitch()
    {
        var settings = ConfigureAnswer.Settings(ConfigureAnswer.SettingQueries.Select(_ => (IReadOnlyList<KustoRow>)[]).ToList());
        var answered = ConfigureAnswer.EnrichSettings(settings, [])["settings"]!.AsArray();

        Assert.Equal(settings.Where(setting => (setting.Least, setting.Most, setting.Step) == (0, 1, 1)).Select(setting => setting.Key), answered.Where(each => each!["control"]!.ToString() == "switch").Select(each => each!["key"]!.ToString()));
    }

    // The page's list of rules says the live numbers, and shows a decision only while it is in force.
    [Fact]
    public void TheRulesSayTheLiveNumbersAndTheDecisionInForce()
    {
        static Decision Recorded(RecallRule rule, string status) => new(rule.DecisionId, Now, "eve", "Decision", "A claim", "What was decided", "Why", "", status, "", "recall", "");
        IReadOnlyList<IReadOnlyList<KustoRow>> live = ConfigureAnswer.SettingQueries.Select((_, index) => (IReadOnlyList<KustoRow>)(index == 1 ? [SavedThreshold(7)] : [])).ToList();

        var rules = ConfigureAnswer.EnrichSettings(ConfigureAnswer.Settings(live), [Recorded(RecallRules.IgnoreFigurative, DecisionsTable.InForce), Recorded(RecallRules.GoldOnce, DecisionsTable.Replaced)])["rules"]!.AsArray();
        System.Text.Json.Nodes.JsonNode Shown(RecallRule rule) => rules.Single(each => each!["name"]!.ToString() == rule.Name)!;

        Assert.Equal("At most 7 come back for each part of what you said.", Shown(RecallRules.MostPacked)["does"]!.ToString());
        Assert.Equal("A memory has to score 0.5 or more.", Shown(RecallRules.Bar)["does"]!.ToString());
        Assert.All(new[] { (RecallRules.MostPacked, "mostPacked", "7"), (RecallRules.Bar, "similarityThreshold", "0.5"), (RecallRules.StandsOut, "", "") },
            set => Assert.Equal((set.Item2, set.Item3), (Shown(set.Item1)["setting"]!.ToString(), Shown(set.Item1)["number"]!.ToString())));
        Assert.Equal("What was decided", Shown(RecallRules.IgnoreFigurative)["decision"]!["decided"]!.ToString());
        Assert.Null(Shown(RecallRules.GoldOnce)["decision"]);
        Assert.Equal("Nobody Has Asked You", Shown(RecallRules.Questions)["word"]!.ToString());
    }

    // Gold's clock is turned on from the page alone, since it spends by itself from then on; a chat may turn it off, and change everything else.
    [Theory]
    [InlineData("""{"goldOnSchedule":1}""", 0, "Gold's memories on")]
    [InlineData("""{"goldNodesOnSchedule":1,"mostPacked":7}""", 0, "Gold's nodes on, and nothing beside it saved")]
    [InlineData("""{"goldOnSchedule":0,"mostPacked":7}""", 1, "off, which it is already, and another setting")]
    public async System.Threading.Tasks.Task A_chat_never_turns_Golds_clock_on(string given, int written, string equivalenceClass)
    {
        var commands = new List<string>();
        var tools = new maas.Functions.ConfigureTools((_, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<KustoRow>>([]), (command, _) => { commands.Add(command); return System.Threading.Tasks.Task.CompletedTask; });

        var chat = (await tools.SetEnrichSettingsWithNoPressAsync(System.Text.Json.Nodes.JsonNode.Parse(given)!.AsObject(), default))!;
        Assert.True(written == commands.Count && written > 0 == chat["saved"]!.GetValue<bool>(), $"{equivalenceClass}: {commands.Count}, {chat["message"]}");

        commands.Clear();
        await tools.SetEnrichSettingsAsync(System.Text.Json.Nodes.JsonNode.Parse(given)!.AsObject(), default);
        Assert.NotEmpty(commands);
    }

    // set_enrich_settings writes a row only for a setting that differs from the live one, and refuses the whole change when one is out of bounds.
    [Fact]
    public void SetEnrichSettingsWritesOnlyWhatChangedAndRefusesOutOfBounds()
    {
        IReadOnlyList<IReadOnlyList<KustoRow>> none = ConfigureAnswer.SettingQueries.Select(_ => (IReadOnlyList<KustoRow>)[]).ToList();
        var live = ConfigureAnswer.Settings(none);

        var (one, nothingRefused) = ConfigureAnswer.Change(System.Text.Json.Nodes.JsonNode.Parse("""{"mostPacked":7,"similarityThreshold":0.5}""")!.AsObject(), live, none, Now);
        var (none2, outOfBounds) = ConfigureAnswer.Change(System.Text.Json.Nodes.JsonNode.Parse("""{"similarityThreshold":2}""")!.AsObject(), live, none, Now);
        var (_, unchanged) = ConfigureAnswer.Change(System.Text.Json.Nodes.JsonNode.Parse("{}")!.AsObject(), live, none, Now);

        Assert.Null(nothingRefused);
        Assert.Single(one);
        Assert.Empty(none2);
        Assert.StartsWith("Similarity threshold:", outOfBounds);
        Assert.NotNull(unchanged);
    }

    // Bronze Padding and Silver Padding are counts of transcripts the chunkers read: a whole count in bounds is saved under the Chunk stage, a part
    // of one or one past the bound is refused, and with nothing saved each reads its default, one before for Bronze and two before, none after, for Silver.
    [Theory]
    [InlineData("bronzePadding", 2, null, "a whole count in bounds")]
    [InlineData("bronzePadding", 1.5, "Bronze Padding: The bronze padding is a count of transcripts, so it must be a whole number.", "part of a transcript")]
    [InlineData("silverPaddingAfter", 6, "Silver Padding After: The silver padding after must be from 0.0 to 5.0.", "past the bound")]
    public void ThePaddingSettingsSaveAWholeCountOfTranscripts(string key, double value, string? refusal, string equivalenceClass)
    {
        IReadOnlyList<IReadOnlyList<KustoRow>> none = ConfigureAnswer.SettingQueries.Select(_ => (IReadOnlyList<KustoRow>)[]).ToList();
        var live = ConfigureAnswer.Settings(none);

        var (commands, refused) = ConfigureAnswer.Change(new System.Text.Json.Nodes.JsonObject { [key] = value }, live, none, Now);

        Assert.True(refusal == refused, equivalenceClass + ": " + refused);
        Assert.True(refusal is not null || commands.Single().Contains($"\"{HeuristicStages.Chunk}\"", System.StringComparison.Ordinal), equivalenceClass);
        Assert.Equal((1, 2, 0), (RecallRankSetting.BronzePadding.Count([]), RecallRankSetting.SilverPaddingBefore.Count([]), RecallRankSetting.SilverPaddingAfter.Count([])));
    }

    // A retired version and an empty one are not in force, so the tab and the packing never see them.
    [Fact]
    public void OnlyTheInstructionsInForceAreRead()
    {
        string frames = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["FrameType"] = "DataSetHeader" },
            new System.Text.Json.Nodes.JsonObject
            {
                ["FrameType"] = "DataTable",
                ["TableKind"] = "PrimaryResult",
                ["Columns"] = new System.Text.Json.Nodes.JsonArray(new[] { "Id", "Version", "SavedAt", "SavedBy", "Text", "Retired" }
                    .Select(name => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject { ["ColumnName"] = name }).ToArray()),
                ["Rows"] = new System.Text.Json.Nodes.JsonArray(
                    new System.Text.Json.Nodes.JsonArray("no-closing-question", 1, "2026-10-24T00:00:00Z", "seed", "Do not close with a question.", false),
                    new System.Text.Json.Nodes.JsonArray("retired-one", 2, "2026-10-24T00:00:00Z", "Alex", "Say hello first.", true),
                    new System.Text.Json.Nodes.JsonArray("empty-one", 1, "2026-10-24T00:00:00Z", "Alex", "  ", false))
            }).ToJsonString();

        var read = InstructionTable.Read(KustoTable.Read(frames));

        Assert.Equal(new[] { "no-closing-question" }, read.Select(instruction => instruction.Id));
    }

    private static KustoRow SavedThreshold(double value) => KustoTable.Read(
        $$"""[{"FrameType":"DataTable","TableKind":"PrimaryResult","Columns":[{"ColumnName":"Timestamp"},{"ColumnName":"Threshold"},{"ColumnName":"Reason"},{"ColumnName":"Source"}],"Rows":[["2026-12-24T12:00:00Z",{{value}},"trying it","owner"]]}]""").Single();

    private static KustoRow ModelRow(string id, string family) => KustoTable.Read(
        $$"""[{"FrameType":"DataTable","TableKind":"PrimaryResult","Columns":[{"ColumnName":"Id"},{"ColumnName":"Text"},{"ColumnName":"Timestamp"},{"ColumnName":"Source"}],"Rows":[["{{id}}","{{family}}","2026-12-24T12:00:00Z","owner"]]}]""").Single();

    // A job runs the model behind the size chosen for it, and what Deploy All set while none is chosen, so the page and the job read one answer.
    [Theory]
    [InlineData(null, "deployed-model", "", "nothing chosen runs the deployed model")]
    [InlineData("Medium", "claude-sonnet-5-6", "Medium", "a size chosen runs its family's newest, not the older one the judge is held to")]
    [InlineData("Opus", "claude-opus-5-6", "Large", "a choice kept as a family before sizes is still in force")]
    [InlineData("Gone", "deployed-model", "", "what is behind no size is no choice")]
    public async System.Threading.Tasks.Task A_job_runs_the_model_chosen_for_it(string? chosen, string runs, string size, string equivalenceClass)
    {
        var tools = new maas.Functions.JobModelTools(
            (_, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<KustoRow>>(chosen is null ? [] : [ModelRow(JobModels.Rechunk.Id, chosen)]),
            (_, _) => System.Threading.Tasks.Task.CompletedTask, maas.Functions.EvaluationTools.EmbeddedCatalog(), _ => "deployed-model", () => Now);

        Assert.True(runs == await tools.ForAsync(JobModels.Rechunk, default), equivalenceClass);
        Assert.Equal("deployed-model", await tools.ForAsync(JobModels.Distill, default));
        var shown = (await tools.GetAsync(new System.Text.Json.Nodes.JsonObject(), default))!["jobs"]!.AsArray().Single(job => job!["job"]!.GetValue<string>() == JobModels.Rechunk.Id)!;
        Assert.True((runs, size) == (shown["model"]!.GetValue<string>(), shown["size"]!.GetValue<string>()), equivalenceClass);
    }

    // The choices are read once a minute rather than on every call, and a read that fails keeps the last ones, so a busy database moves no job.
    [Fact]
    public async System.Threading.Tasks.Task A_job_keeps_its_model_between_reads_and_through_a_failed_one()
    {
        int reads = 0;
        var now = Now;
        var tools = new maas.Functions.JobModelTools(
            (_, _) => ++reads == 1 ? System.Threading.Tasks.Task.FromResult<IReadOnlyList<KustoRow>>([ModelRow(JobModels.Chunk.Id, "Large")]) : throw new System.InvalidOperationException("busy"),
            (_, _) => System.Threading.Tasks.Task.CompletedTask, maas.Functions.EvaluationTools.EmbeddedCatalog(), _ => "deployed-model", () => now);

        string first = await tools.ForAsync(JobModels.Chunk, default);
        await tools.ForAsync(JobModels.Chunk, default);
        Assert.Equal(1, reads);
        now += maas.Functions.JobModelTools.ChoicesKept;
        Assert.Equal((first, 2), (await tools.ForAsync(JobModels.Chunk, default), reads));
        Assert.NotEqual("deployed-model", first);
    }

    // Every prompt written in the code, found by its type, so one added and never listed fails here and not on his page. What is read in as it runs is left out of the match.
    [Fact]
    public void Every_prompt_eve_sends_is_on_the_list()
    {
        const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        var types = typeof(ModelPrompt).Assembly.GetTypes().Where(type => type != typeof(ModelPrompt) && type.Namespace?.StartsWith("maas", System.StringComparison.Ordinal) == true).ToList();
        var written = types.SelectMany(type => type.GetMethods(own)).Where(method => method.ReturnType == typeof(ModelPrompt) && method.GetParameters().All(given => given.ParameterType != typeof(ModelPrompt)))
            .Select(method => (ModelPrompt)method.Invoke(null, method.GetParameters().Select(given => given.ParameterType == typeof(string) ? (object)"given" : maas.Functions.ManagerJobs.SecurityDaily).ToArray())!);
        var listed = maas.Functions.ModelPrompts.Listed([]).Select(each => each.Prompt).ToList();
        Assert.Equal(written.Select(prompt => prompt.Name).Order(), listed.Select(prompt => prompt.Name).Order());

        // Words kept as a bare string say nothing of what they do. These three are sent by no call today.
        string[] unsent = ["ChallengeAssessment.Instruction", "DevilsAdvocate.Instruction", "TurnSummary.RestateInstruction"];
        var bare = types.SelectMany(type => type.GetFields(own).Where(field => field.FieldType == typeof(string)).Select(field => (Name: $"{type.Name}.{field.Name}", Text: (string?)field.GetValue(null))))
            .Where(field => field.Text?.Length > 200 && field.Name.Replace(">k__BackingField", string.Empty, System.StringComparison.Ordinal).EndsWith("Instruction", System.StringComparison.Ordinal)).Select(field => field.Name);
        Assert.Equal(unsent, bare.Order(System.StringComparer.Ordinal));
    }

    // Each says what it does in one short line, and no two share a name, since a name is how one is asked for.
    [Fact]
    public void A_prompt_says_what_it_does_in_one_line()
    {
        var listed = maas.Functions.ModelPrompts.Listed([]).Select(each => each.Prompt).ToList();
        Assert.Equal(listed.Count, listed.Select(prompt => prompt.Name).Distinct(System.StringComparer.OrdinalIgnoreCase).Count());
        Assert.Empty(listed.Where(prompt => prompt.Words.Length == 0 || new[] { prompt.Does }.Concat(prompt.Also).Any(line => line.Length is < 10 or > 90 || line.IndexOf('.') != line.Length - 1)).Select(prompt => prompt.Name));
    }

    // get_prompts gives the words that are sent and the size chosen now, whichever way a prompt's size is settled.
    [Theory]
    [InlineData("re-chunk", "Large", "one whose size is chosen in Settings, asked for in any case")]
    [InlineData("Select Memories", "Small", "one of whole Silver's, Small unless a make names another")]
    [InlineData("Judge", "Medium", "the judge, held to one model")]
    [InlineData("Answer", "Named by Each Evaluation", "one with no size of its own")]
    [InlineData("Nothing", null, "a name no prompt has")]
    public async System.Threading.Tasks.Task A_prompt_is_read_with_the_size_it_runs_on(string name, string? size, string equivalenceClass)
    {
        var tools = new maas.Functions.JobModelTools((_, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<KustoRow>>([ModelRow(JobModels.Rechunk.Id, "Large")]),
            (_, _) => System.Threading.Tasks.Task.CompletedTask, maas.Functions.EvaluationTools.EmbeddedCatalog(), _ => "claude-haiku-5-5", () => Now);

        var answer = maas.Functions.ModelPrompts.Answer(name, await tools.RunsOnAsync(default), []);

        var read = answer["prompts"]!.AsArray().SingleOrDefault();
        Assert.True(size == read?["size"]?.GetValue<string>(), equivalenceClass);
        Assert.Equal(size is null, answer["message"] is not null);
        if (name == "re-chunk")
            Assert.Equal(ChunkRechunking.Instruction.Words, read!["words"]!.GetValue<string>());
    }

    // Where a prompt's size is chosen: its job's, by the id set_model takes, its own, or nowhere; and one whose job is paused says so, since the page leaves it out.
    [Theory]
    [InlineData("Real-Time Chunk", "modelRealTimeChunk", false, false, "its job's")]
    [InlineData("Select Memories", null, true, false, "its own")]
    [InlineData("Judge", "modelJudge", false, false, "its job's")]
    [InlineData("Re-Chunk", "modelRechunk", false, true, "paused")]
    [InlineData("Distill Chunks", "modelDistillChunks", false, true, "paused, the other one")]
    public void A_prompt_says_where_its_size_is_chosen(string name, string? job, bool sized, bool paused, string equivalenceClass)
    {
        var prompt = maas.Functions.ModelPrompts.Answer(name, _ => ("Small", "a-model"), [])["prompts"]!.AsArray().Single()!;

        Assert.True((job, sized, paused) == (prompt["job"]?.GetValue<string>(), prompt["sized"]!.GetValue<bool>(), prompt["paused"]!.GetValue<bool>()), equivalenceClass);
        Assert.Equal("a-model", prompt["model"]!.GetValue<string>());
    }

    // Every tier says in one line what its prompts do between them, since no prompt of it says so for the rest.
    [Fact]
    public void A_tier_says_what_it_does_in_one_line()
        => Assert.Empty(PromptTable.Tiers.Where(tier => tier.Does.Length is < 10 or > 100 || tier.Does.IndexOf('.') != tier.Does.Length - 1).Select(tier => tier.Name));

    private static IReadOnlyList<KustoRow> PromptRows(int version, string savedBy) => KustoTable.Read(
        $$"""[{"FrameType":"DataTable","TableKind":"PrimaryResult","Columns":[{"ColumnName":"PromptId"},{"ColumnName":"Version"},{"ColumnName":"SavedAt"},{"ColumnName":"SavedBy"},{"ColumnName":"Source"},{"ColumnName":"Text"}],"Rows":[["find",{{version}},"2026-12-29T12:00:00Z","{{savedBy}}","","Finds things."]]}]""");

    private static readonly PromptTable.Kept FindKept = PromptTable.Named("Find", [])!;

    private static PromptTable.Version FindVersion(int number, string words) => new("find", number, Now, "deploy", "", words);

    // set_prompt saves new words or an earlier version's as the next version, and refuses what would save nothing or lose a change made since. Its place, size, use and what it reads change the same way.
    [Theory]
    [InlineData("{\"words\":\"New\",\"because\":\"shorter\",\"readVersion\":2}", "3 by a1b2: shorter", "new words")]
    [InlineData("{\"words\":\"New\",\"askedInChat\":true}", "3 by eve: ", "words a chat asked for and a press started")]
    [InlineData("{\"version\":1}", "3 by a1b2: Version 1 put back", "an earlier version")]
    [InlineData("{\"version\":2}", "already says this", "the version in force")]
    [InlineData("{\"version\":7}", "no version 7", "a version there never was")]
    [InlineData("{}", "not both", "nothing to save")]
    [InlineData("{\"version\":1,\"words\":\"New\"}", "not both", "two things to save")]
    [InlineData("{\"version\":1,\"readVersion\":1}", "changed since you read it", "read before the last change")]
    [InlineData("{\"inUse\":false}", "3 by a1b2: Turned off", "turned off with its words as they were")]
    [InlineData("{\"inUse\":true}", "already says this", "turned on when it is on")]
    [InlineData("{\"position\":25,\"size\":\"medium\",\"reads\":\"refused memories\"}", "3 by a1b2: Moved to place 25, Reads Refused Memories, Runs on Medium", "every setting at once, in any case")]
    [InlineData("{\"position\":0}", "a number from 1", "no place")]
    [InlineData("{\"size\":\"Huge\"}", "size is one of", "no such size")]
    [InlineData("{\"reads\":\"some\"}", "reads is one of", "nothing a prompt can read")]
    [InlineData("{\"newName\":\"Pick Memories\"}", "3 by a1b2: Named Pick Memories", "a new name alone")]
    [InlineData("{\"newName\":\"Select Memories\"}", "already says this", "the name it has")]
    [InlineData("{\"newName\":\"write memory\"}", "another prompt is named Write Memory", "a name another has, in any case")]
    [InlineData("{\"newName\":\"...\"}", "needs a short name", "a name with no letter in it")]
    public void A_prompt_changes_by_a_version(string body, string expected, string equivalenceClass)
    {
        var given = System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject();
        given["userId"] = "a1b2";

        var (version, refusal) = PromptTable.Change(given, FindKept, [FindVersion(2, SilverMaking.SelectMemories.Words + " More."), FindVersion(1, SilverMaking.SelectMemories.Words)], Now);

        Assert.True(version is null ? refusal!.Contains(expected, System.StringComparison.Ordinal) : $"{version.Number} by {version.SavedBy}: {version.Why}" == expected, $"{equivalenceClass}: {refusal}");
        if (equivalenceClass == "an earlier version")
            Assert.Equal(SilverMaking.SelectMemories.Words, version!.Words);
    }

    // A new name is a new thing shown: the prompt is found by it and by its first one, its id, its cost and its steps are what they were, and nobody else can take the name its rows are kept by.
    [Fact]
    public void A_prompt_called_something_else_is_still_the_same_prompt()
    {
        PromptTable.Version[] versions = [FindVersion(3, SilverMaking.SelectMemories.Words) with { Name = "Pick Memories" }];
        var renamed = PromptTable.Named("Pick Memories", versions)!;

        Assert.Equal(("Pick Memories", "Find", "find", 3), (renamed.Prompt.Name, renamed.Prompt.Key, PromptTable.IdOf(renamed.Prompt), renamed.Prompt.Version));
        Assert.Equal(renamed.Prompt.Key, PromptTable.Named("find", versions)!.Prompt.Key);
        // One nobody renamed is called what the code calls it now, whatever its rows were saved under.
        Assert.Equal(("Select Memories", "Find"), (PromptTable.Named("Find", [FindVersion(3, "Words") with { Name = "Find" }])!.Prompt.Name, renamed.Prompt.Key));
        Assert.Equal("Pick Memories", PromptTable.InForce(SilverMaking.SelectMemories, versions).Name);
        Assert.Equal("Pick Memories", maas.Functions.ModelPrompts.Answer("Find", _ => ("Small", "a-model"), versions)["prompts"]!.AsArray().Single()!["name"]!.GetValue<string>());
        Assert.Equal("Find", PromptSteps.Judged(renamed.Prompt, [new NodeMaking.Turn("t-1", Now, "Rex", [])], [new NodeMaking.Mention("t-1", "rex", "Rex", [])], new NodeJudging.Reading(new Dictionary<int, string>(), [], [])).Single().Prompt);
        Assert.Contains("was first named Find", PromptTable.Change(new() { ["newName"] = "Find" }, PromptTable.Named("Write Memory", versions)!, [new("write", 1, Now, "deploy", "", "Words")], Now, versions).Refusal, System.StringComparison.Ordinal);
        Assert.Null(PromptTable.Change(new() { ["newName"] = "Find" }, renamed, versions, Now).Refusal);
        // Words saved since keep the name, and only a node prompt's words and name are a person's to change.
        Assert.Equal("Pick Memories", PromptTable.Change(new() { ["version"] = 3, ["inUse"] = false }, renamed, versions, Now).Version!.Name);
        var judge = PromptTable.Named("Judge Words", [])!;
        Assert.Equal("Drop Words", PromptTable.Change(new() { ["newName"] = "Drop Words" }, judge, [new("judge-words", 1, Now, "deploy", "", judge.Prompt.Words)], Now).Version!.Name);
    }

    // What a prompt does is read off the line it opens with, as a person reads it, whether or not that line is a heading.
    [Theory]
    [InlineData("Finds what matters.\nMore", "Finds what matters.", "a plain line")]
    [InlineData("# Finds **what** matters\nMore", "Finds what matters", "a heading with a word in bold")]
    [InlineData("# Rules\nMore", null, "a heading too short to say it")]
    public void A_prompt_does_what_its_first_line_says(string words, string? does, string equivalenceClass)
        => Assert.True((does ?? SilverMaking.SelectMemories.Does) == PromptTable.Named("Find", [FindVersion(2, words)])!.Prompt.Does, equivalenceClass);

    // The words a prompt is built with keep its own rule, or the page would refuse them put back; and a row's columns stand in the table's order, since they are matched by position.
    [Fact]
    public void A_prompts_first_version_is_the_words_in_the_code()
    {
        Assert.All(PromptTable.All, kept => Assert.Null(PromptTable.Refusal(kept.Prompt, kept.Prompt.Words)));
        Assert.All(PromptTable.All, kept => Assert.Contains(KustoText.Quote(kept.Prompt.Words), PromptTable.SeedCommand, System.StringComparison.Ordinal));
        Assert.All(PromptTable.All, kept => Assert.Equal(!kept.InUse, PromptTable.BringUpToDateCommand.Contains(KustoText.Quote(kept.Prompt.Words), System.StringComparison.Ordinal)));
        string header = PromptTable.SeedCommand.Split('\n')[1];
        Assert.Equal(maas.Deploy.GraphSchemaScript.DeclaredTableColumns(EveTables.Prompts), header["datatable(".Length..^1].Split(", ").Select(column => column.Replace(": ", ":", System.StringComparison.Ordinal)));
    }

    // The first rows stand in the table's order, since they are matched by position, and offer Bronze and Silver the types their prompts name today, or the day the rows are read a type would come or go unseen.
    [Fact]
    public void The_types_first_rows_are_the_types_the_prompts_name()
    {
        string header = NodeTypeTable.SeedCommand.Split('\n')[1];
        Assert.Equal(maas.Deploy.GraphSchemaScript.DeclaredTableColumns(EveTables.NodeTypes), header["datatable(".Length..^1].Split(", ").Select(column => column.Replace(": ", ":", System.StringComparison.Ordinal)));
        string Offered(string tier) => string.Join(", ", NodeTypeTable.First.Where(type => type.OfferedTo.Contains(tier)).Select(type => type.Name));
        Assert.Contains($": {Offered(NodeTiers.BronzeNodeTier)}.", ThingPrompts.BronzeNode.Words, System.StringComparison.Ordinal);
        Assert.Contains($"one of {Offered(NodeTiers.SilverNodeTier)}, {NodeMaking.OtherType}.", NodeMaking.GroupWords.Words, System.StringComparison.Ordinal);
        Assert.All(new[] { ThingPrompts.BronzeNode, NodeMaking.GroupWords }, prompt => Assert.Equal(prompt.Words, KnownNodeTypes.BuiltWith.Told(prompt).Sent));
        Assert.All(NodeTypeTable.First.Where(type => type.Means.Length > 0), type => Assert.Contains($"{type.Means[2..]} is an {type.Name}.", ThingPrompts.BronzeNode.Words, System.StringComparison.Ordinal));
    }

    // A prompt whose words hold the very list of types is sent as it stands, so nothing is said twice; any difference is told beneath it, or a type added would never be used.
    [Theory]
    [InlineData("a type, one of person, event, other.", "person,event", false, "the same list")]
    [InlineData("a type, one of person, event, idea, other.", "person,event", true, "one in the words that is offered no more")]
    [InlineData("a type, one of person, other.", "person,event", true, "one the words do not have")]
    [InlineData("a type, one of event, person, event, other.", "person,event", true, "the list inside a longer one")]
    [InlineData("a type, one of person, event, other, idea.", "person,event", true, "the list with one more behind it")]
    [InlineData("a type.", "person,event", true, "no list at all")]
    public void A_prompt_is_told_the_types_its_words_do_not_hold(string words, string types, bool told, string equivalenceClass)
    {
        var known = new KnownNodeTypes([.. types.Split(',').Select(name => new NodeTypeTable.NodeType(name, name, string.Empty, false, [NodeTiers.SilverNodeTier]))]);

        Assert.True(told == known.Told(NodeMaking.GroupWords with { Words = words }).Sent.EndsWith(": person, event, other.", System.StringComparison.Ordinal) && (told || known.Told(NodeMaking.GroupWords with { Words = words }).Sent == words), equivalenceClass);
    }

    // The chunk prompt is read by its kinds and by NONE, not by names in quotation marks: words that drop one are refused, and new ones that keep them all are not.
    [Theory]
    [InlineData("Write fact: opinion: preference: plan: question: joke: or NONE.", null, "every kind and NONE, in other words")]
    [InlineData("Write fact: opinion: preference: plan: question: or NONE.", null, "no word for a figure of speech, which a prompt of its own may mark")]
    [InlineData("Write fact: opinion: preference: plan: or NONE.", "question", "a kind gone")]
    [InlineData("Write facts, opinion, preference, plan, question or none.", "fact, NONE", "a kind and NONE there only as other words")]
    public void A_chunk_prompt_keeps_its_kinds(string words, string? missing, string equivalenceClass)
    {
        string? refusal = PromptTable.Refusal(TurnSummary.Instruction, words);
        Assert.True(missing is null ? refusal is null : refusal!.Contains($"asks for {missing}.", System.StringComparison.Ordinal), $"{equivalenceClass}: {refusal}");
    }

    // What a call costs is its own calls' average at today's price on today's model; it says when it is only an estimate, and never calls an unpriced call free.
    [Theory]
    [InlineData("Real-Time Chunk", true, "$0.0020 a call, 2 calls in the last day for $0.0040", "one with calls since its words were changed")]
    [InlineData("Real-Time Chunk", false, "About $0.0020 a call, an estimate from before its words were changed, 2 calls in the last day for $0.0040", "one not called since")]
    [InlineData("Select Memories", true, "$0.0020 a call, the average of the 5 prompts counted together, 2 calls in the last day for $0.0040", "one whose calls are counted with others'")]
    [InlineData("Write Memory", true, "$0.0020 a call, the average of the 5 prompts counted together, 2 calls in the last day for $0.0040", "another of the same, whose sum is said already")]
    [InlineData("Judge Words", true, " a call for its words alone, an estimate, not called in the last day", "one not called this week")]
    [InlineData("Answer", true, null, "one with no model of its own")]
    public void A_prompt_says_what_a_call_costs(string name, bool sinceSaved, string? says, string equivalenceClass)
    {
        var prompts = maas.Functions.ModelPrompts.Listed([]).Select(each => each.Prompt).ToList();
        var prompt = prompts.Single(each => each.Name == name);
        var rates = new CostRateTable([new CostRate("claude-haiku-5-5", System.DateTimeOffset.UnixEpoch, 1m, 0m, 0m, 5m)]);
        PromptCosts.Calls[] calls = [new(TurnSummary.Caller, "claude-haiku-5-5", sinceSaved, true, 2, 1000, 0, 0, 600), new(SilverMaking.Caller, "claude-haiku-5-5", sinceSaved, true, 2, 1000, 0, 0, 600)];

        var cost = PromptCosts.Of(prompt, prompts, name == "Answer" ? null : "claude-haiku-5-5", calls, rates, Now);

        Assert.True(says is null ? cost is null : cost!["says"]!.GetValue<string>().EndsWith(says, System.StringComparison.Ordinal), $"{equivalenceClass}: {cost?["says"]}");
        // The page's column says the same in two short lines, still owning up to an estimate and an average.
        if (cost is null)
            return;
        // One sum is said once, by the first of those it is for, and the rest say whose it is with.
        var (call, day) = (cost["call"]!.GetValue<string>(), cost["day"]!.GetValue<string>());
        if (name == "Write Memory")
            Assert.Equal(("With Select Memories", ""), (call, day));
        else
            Assert.Equal((says!.Contains("estimate", System.StringComparison.Ordinal), says.Contains("average", System.StringComparison.Ordinal), says.Contains("not called", System.StringComparison.Ordinal) ? "None in the last day" : "2 in the last day, $0.0040" + (says.Contains("average", System.StringComparison.Ordinal) ? ", all 5 together" : "")),
                (call.StartsWith("About ", System.StringComparison.Ordinal), call.EndsWith(" on average", System.StringComparison.Ordinal), day));
    }

    // Only a changed prompt that is alone under its caller is told apart by when it was saved: its first version is the words sent before, and a shared caller's calls are nobody's.
    [Fact]
    public void Only_calls_since_a_change_are_counted_apart()
    {
        var prompts = maas.Functions.ModelPrompts.Listed([]).Select(each => each.Prompt).ToList();
        PromptTable.Version Of(string id, int number) => new(id, number, Now, "a1b2", "", "Words");
        Assert.Contains("SinceSaved = true", PromptCosts.Query(prompts, [Of("real-time-chunk", 1), Of("find", 2)]), System.StringComparison.Ordinal);
        Assert.Contains($"case(Caller == \"{TurnSummary.Caller}\", Timestamp >= {KustoText.Time(Now)}, true)", PromptCosts.Query(prompts, [Of("real-time-chunk", 2)]), System.StringComparison.Ordinal);
    }

    // The chunk prompt is read once a minute whatever a history load asks of it, and at once after a save.
    [Fact]
    public async System.Threading.Tasks.Task A_kept_prompt_is_read_once_a_minute_and_after_a_save()
    {
        var now = Now;
        int reads = 0;
        var row = PromptRows(4, "a1b2");
        var tools = new maas.Functions.PromptTools((query, _) => { reads += query == PromptTable.InForceQuery ? 1 : 0; return System.Threading.Tasks.Task.FromResult(row); },
            (_, _) => System.Threading.Tasks.Task.CompletedTask, _ => System.Threading.Tasks.Task.FromResult<System.Func<ModelJob, (string, string?)>>(_ => ("Small", null)), () => now);

        Assert.Equal((4, "Finds things."), ((await tools.InUseAsync(PromptTable.SilverChunk, default))[0].Version, (await tools.InUseAsync(PromptTable.SilverChunk, default))[0].Words));
        Assert.Equal(1, reads);
        await tools.SetAsync(new System.Text.Json.Nodes.JsonObject { ["name"] = "find", ["words"] = SilverMaking.SelectMemories.Words }, default);
        await tools.InUseAsync(PromptTable.SilverChunk, default);
        // The save itself reads them once, to know the prompt it is given.
        Assert.Equal(3, reads);
        now += maas.Functions.PromptTools.WordsKept;
        await tools.InUseAsync(PromptTable.SilverChunk, default);
        Assert.Equal(4, reads);
    }

    // What a version changed is told by the sentences that went and came, not the whole of both.
    [Fact]
    public void A_version_says_what_it_changed()
    {
        var (gone, came) = PromptTable.Changes("Keep this. Lose this.\n- A rule.", "Keep this. Add this.\n- A rule.");
        Assert.Equal(["Lose this."], gone);
        Assert.Equal(["Add this."], came);
    }

    // A read that fails stops no job: the last words read go on, and the code's before any were.
    [Fact]
    public async System.Threading.Tasks.Task A_prompt_is_still_there_when_the_table_is_not()
    {
        bool busy = true;
        var warned = new List<string>();
        var row = PromptRows(4, "a1b2");
        var tools = new maas.Functions.PromptTools((_, _) => busy ? throw new System.InvalidOperationException("busy") : System.Threading.Tasks.Task.FromResult(row),
            (_, _) => System.Threading.Tasks.Task.CompletedTask, _ => System.Threading.Tasks.Task.FromResult<System.Func<ModelJob, (string, string?)>>(_ => ("Small", "claude-haiku-5-5")), () => Now, warned.Add);

        Assert.Empty(await tools.InForceAsync(default));
        busy = false;
        Assert.Equal(4, Assert.Single(await tools.InForceAsync(default)).Number);
        busy = true;
        Assert.Equal(4, Assert.Single(await tools.InForceAsync(default)).Number);
        Assert.Equal(2, warned.Count);
    }

    // set_prompt writes one row for a prompt kept in the table and answers with it, and refuses one whose words are still in the code or that eve does not have.
    [Theory]
    [InlineData("find", 1, "Saved as version 2", null, "one kept in the table, in any case")]
    [InlineData("find", 0, "already has a prompt named Select Memories", "Silver Chunk", "one asked for as new, whose press said it was added")]
    [InlineData("Judge", 0, "still has its words in eve's code", null, "one whose words are in the code")]
    [InlineData("Nothing", 0, "no prompt is named Nothing", null, "a name no prompt has")]
    public async System.Threading.Tasks.Task Only_a_prompt_kept_in_the_table_is_changed(string name, int written, string says, string? tier, string equivalenceClass)
    {
        var commands = new List<string>();
        var row = PromptRows(1, "deploy");
        var tools = new maas.Functions.PromptTools((_, _) => System.Threading.Tasks.Task.FromResult(row),
            (command, _) => { commands.Add(command); return System.Threading.Tasks.Task.CompletedTask; }, _ => System.Threading.Tasks.Task.FromResult<System.Func<ModelJob, (string, string?)>>(_ => ("Small", "claude-haiku-5-5")), () => Now);

        var answer = (await tools.SetAsync(new System.Text.Json.Nodes.JsonObject { ["name"] = name, ["words"] = SilverMaking.SelectMemories.Words, ["tier"] = tier, ["userId"] = "a1b2" }, default))!;

        Assert.True(written == commands.Count && answer["message"]!.GetValue<string>().Contains(says, System.StringComparison.Ordinal), $"{equivalenceClass}: {answer["message"]}");
        if (written > 0)
            Assert.Equal((2, SilverMaking.SelectMemories.Words, 2), (answer["prompts"]![0]!["saved"]!["version"]!.GetValue<int>(), answer["prompts"]![0]!["words"]!.GetValue<string>(), answer["history"]!.AsArray().Count));
    }

    // A prompt waits on To Review from the version that was not looked at, one in use, and never for what was gone over before marks were kept.
    [Theory]
    [InlineData("Find", 2, "2026-12-31T12:00:00Z", false, null, "", "one gone over before marks were kept")]
    [InlineData("Find", 3, "2027-01-01T05:00:00Z", false, null, "Changed", "one changed since")]
    [InlineData("Find", 3, "2027-01-01T05:00:00Z", false, 3, "", "one looked at")]
    [InlineData("Find", 4, "2027-01-01T05:00:00Z", false, 3, "Changed", "one changed after it was looked at")]
    [InlineData("Find", 4, "2027-01-01T05:00:00Z", true, 3, "", "one turned off")]
    [InlineData("Say Less", 1, "2027-01-01T05:00:00Z", false, null, "New", "one just added")]
    [InlineData("Tin Node", 2, "2027-01-02T13:00:00Z", true, null, "", "one switched off, its words changed and never looked at")]
    public void A_prompt_waits_until_it_is_looked_at(string name, int version, string savedAt, bool off, int? lookedAt, string expected, string equivalenceClass)
    {
        var saved = new PromptTable.Version(PromptTable.IdOf(name), version, System.DateTimeOffset.Parse(savedAt, System.Globalization.CultureInfo.InvariantCulture), "eve", "", "Words") { Name = name == "Find" ? "" : name, Tier = name == "Say Less" ? "Silver Chunk" : "", Off = off };
        Dictionary<string, int> marks = lookedAt is { } last ? new() { [saved.PromptId] = last } : [];
        Assert.True(expected == maas.Functions.ModelPrompts.Answer(name, _ => ("Small", "a-model"), [saved], lookedAt: marks)["prompts"]!.AsArray().Single()!["review"]!.GetValue<string>(), equivalenceClass);
    }

    // What changed is set against the version looked at last and not only the one before, and a new one is set against none.
    [Theory]
    [InlineData(1, 1, "One.", "Three.", "two versions since")]
    [InlineData(3, 3, "", "", "nothing since")]
    [InlineData(null, null, "", "", "never looked at")]
    public void What_changed_is_since_it_was_looked_at(int? lookedAt, int? since, string gone, string came, string equivalenceClass)
    {
        PromptTable.Version Of(int number, string words) => new("find", number, new System.DateTimeOffset(2027, 1, 1, 0, 0, 0, System.TimeSpan.Zero), "eve", "", words);
        var changed = PromptTable.SinceLookedAt([Of(3, "Same. Three."), Of(2, "Same. Two."), Of(1, "Same. One.")], lookedAt);
        Assert.True((since, gone, came) == (changed["since"]?.GetValue<int>(), string.Join("|", changed["out"]!.AsArray()), string.Join("|", changed["in"]!.AsArray())), $"{equivalenceClass}: {changed}");
    }

    private sealed class OneList : maas.Functions.IReadingStore
    {
        private string? _text;
        public bool Busy { get; set; }
        public System.Threading.Tasks.Task<(string Text, string Version)?> ReadAsync(string id, System.Threading.CancellationToken cancellationToken)
            => Busy ? throw new System.InvalidOperationException("busy") : System.Threading.Tasks.Task.FromResult<(string, string)?>(_text is null ? null : (_text, "1"));
        public System.Threading.Tasks.Task<string?> WriteAsync(string id, string text, string? version, System.Threading.CancellationToken cancellationToken)
        {
            _text = text;
            return System.Threading.Tasks.Task.FromResult<string?>("2");
        }
    }

    // Looked At marks the version that was read, writes nothing to the prompt, is refused once a newer one is saved and from a chat; one only moved after it stays looked at, and a list that can't be read hides nothing.
    [Fact]
    public async System.Threading.Tasks.Task Looked_at_is_kept_with_the_version()
    {
        var (commands, warned, kept) = (new List<string>(), new List<string>(), new OneList());
        var rows = KustoTable.Read("""[{"FrameType":"DataTable","TableKind":"PrimaryResult","Columns":[{"ColumnName":"PromptId"},{"ColumnName":"Version"},{"ColumnName":"SavedAt"},{"ColumnName":"SavedBy"},{"ColumnName":"Source"},{"ColumnName":"Text"}],"Rows":[["find",4,"2027-01-01T12:00:00Z","eve","","Finds things."]]}]""");
        var tools = new maas.Functions.PromptTools((_, _) => System.Threading.Tasks.Task.FromResult(rows), (command, _) => { commands.Add(command); return System.Threading.Tasks.Task.CompletedTask; },
            _ => System.Threading.Tasks.Task.FromResult<System.Func<ModelJob, (string, string?)>>(_ => ("Small", "a-model")), () => Now, warned.Add, lookedAt: new maas.Functions.PromptsLookedAt(kept, () => Now));
        async System.Threading.Tasks.Task<string> Review() => (await tools.GetAsync(new() { ["name"] = "Find" }, default))!["prompts"]![0]!["review"]!.GetValue<string>();
        System.Threading.Tasks.Task<System.Text.Json.Nodes.JsonNode?> Press(int version) => tools.SetAsync(new() { ["name"] = "Find", ["lookedAt"] = version }, default);

        Assert.Equal("Changed", await Review());
        Assert.Contains("is at version 4 now", (await Press(3))!["message"]!.GetValue<string>(), System.StringComparison.Ordinal);
        Assert.False((await tools.SetFromChatAsync(null!, new() { ["name"] = "Find", ["lookedAt"] = 4 }, default))!["saved"]!.GetValue<bool>());
        Assert.Equal("Changed", await Review());
        var marked = (await Press(4))!;
        Assert.Equal((true, "", ""), (marked["saved"]!.GetValue<bool>(), marked["prompts"]![0]!["review"]!.GetValue<string>(), await Review()));
        Assert.Empty(commands);

        var moved = await tools.SetAsync(new() { ["name"] = "Find", ["position"] = 15 }, default);
        Assert.Equal((5, ""), (moved!["prompts"]![0]!["saved"]!["version"]!.GetValue<int>(), moved["prompts"]![0]!["review"]!.GetValue<string>()));
        var worded = await tools.SetAsync(new() { ["name"] = "Find", ["words"] = "Finds more." }, default);
        Assert.Equal("Saved as version 5. In use within a minute.", worded!["message"]!.GetValue<string>());

        kept.Busy = true;
        Assert.Equal("Changed", await Review());
        Assert.Contains("could not be read", warned[^1], System.StringComparison.Ordinal);
    }

    private const string OldWording = "Tell it briefly. Never guess.\nLeave jokes out.", NewWording = "Tell it kindly. Never guess.\nLeave jokes out.";

    // His yes counts when eve's answer just before it showed the very words, whole or each sentence that goes and comes, and what he said is plainly a yes; the rest waits for his press.
    [Theory]
    [InlineData("Yes, save it.", "yes, save it", "Here it is:\n> Tell it **kindly**. Never guess.\n> Leave jokes out.", "", "a yes to the whole wording, a chat's own marks aside")]
    [InlineData("Perfect. What's next?", "Perfect.", "\"Tell it briefly.\" becomes \"Tell it kindly.\"", "", "a yes to what goes and what comes, with a question after it")]
    [InlineData("Save this: Tell it kindly. Never guess. Leave jokes out.", "Save this", "Good morning.", "", "his own typed words, with a no among them that is the wording's")]
    [InlineData("Yes, save it.", "yes, save it", "It will say \"Tell it kindly.\" now.", ApprovedWording.NotShown, "what goes left unsaid")]
    [InlineData("Yes, save it.", "yes, save it", "Shall I look at the graph?", ApprovedWording.NotShown, "a yes to something else")]
    [InlineData("Should I save it?", "save it", "Tell it kindly. Never guess. Leave jokes out.", ApprovedWording.NotAYes, "a question")]
    [InlineData("Yes. No, wait.", "Yes.", "Tell it kindly. Never guess. Leave jokes out.", ApprovedWording.NotAYes, "a yes taken back")]
    [InlineData("Don’t save it.", "save it", "Tell it kindly. Never guess. Leave jokes out.", ApprovedWording.NotAYes, "a yes cut out of a no")]
    [InlineData("That's a kinder one.", "That's a kinder one.", "Tell it kindly. Never guess. Leave jokes out.", ApprovedWording.NotAYes, "words that are no yes")]
    [InlineData("Tell me about the lake.", "yes, save it", "Tell it kindly. Never guess. Leave jokes out.", ApprovedWording.NotFound, "words he never said")]
    public void A_wording_he_said_yes_to_is_told_from_the_rest(string prompt, string quote, string answered, string why, string equivalenceClass)
        => Assert.True(why == ApprovedWording.Why([new(Now.AddMinutes(-3), "Make Find kinder.", answered), new(Now.AddMinutes(-1), prompt, "")], quote, OldWording, NewWording, Now), equivalenceClass);

    // An answer between the wording and his yes, a yes over an hour old, and lines only moved about all wait; the turn's own answer, recorded already, does not hide the one before it.
    [Fact]
    public void A_yes_is_held_to_the_answer_just_before_it()
    {
        ApprovedWording.Said shown = new(Now.AddMinutes(-9), "Make Find kinder.", NewWording), between = new(Now.AddMinutes(-5), "How is the weather?", "Fine."), yes = new(Now.AddMinutes(-1), "Yes, save it.", "");

        Assert.Equal("", ApprovedWording.Why([yes, shown, yes with { At = yes.At.AddSeconds(-2), Response = "Saved." }], yes.Prompt, OldWording, NewWording, Now));
        Assert.Equal(ApprovedWording.NotShown, ApprovedWording.Why([shown, between, yes], yes.Prompt, OldWording, NewWording, Now));
        Assert.Equal(ApprovedWording.NotFound, ApprovedWording.Why([shown, yes], yes.Prompt, OldWording, NewWording, Now.AddHours(1)));
        Assert.Equal(ApprovedWording.NotShown, ApprovedWording.Why([shown with { Response = "Tell it briefly. Tell it kindly." }, yes], yes.Prompt, OldWording, "Leave jokes out.\nTell it kindly. Never guess.", Now));
    }

    private sealed class KeptAsks : IWaitingAskStore
    {
        public readonly Dictionary<string, string> Asks = [];
        public System.Threading.Tasks.Task WriteAsync(string id, string ask, System.Threading.CancellationToken cancellationToken) { Asks.Add(id, ask); return System.Threading.Tasks.Task.CompletedTask; }
        public System.Threading.Tasks.Task<IReadOnlyList<(string Id, string Ask)>> ListAsync(System.Threading.CancellationToken cancellationToken)
            => System.Threading.Tasks.Task.FromResult<IReadOnlyList<(string Id, string Ask)>>(Asks.Select(pair => (pair.Key, pair.Value)).ToList());
        public System.Threading.Tasks.Task<string?> TakeAsync(string id, System.Threading.CancellationToken cancellationToken) => System.Threading.Tasks.Task.FromResult(Asks.Remove(id, out var ask) ? ask : null);
    }

    // set_prompt from a chat: his yes found, though it lands some seconds late, saves the words as eve's with what he said and clears the same ask left waiting; no quotation, one not found, or anything besides the words saves nothing and asks for nothing.
    [Theory]
    [InlineData("Yes, save it.", null, 1, 0, null, "his yes found")]
    [InlineData(null, null, 0, 1, null, "no quotation, and only the ask from before still there")]
    [InlineData("Go ahead, I love it.", null, 0, 1, ApprovedWording.NotFound, "a quotation he never said")]
    [InlineData("Yes, save it.", "inUse", 0, 1, ApprovedWording.NotCovered, "a yes to the words, sent with something more")]
    public async System.Threading.Tasks.Task A_chat_saves_only_what_he_said_yes_to(string? quote, string? besides, int saved, int waiting, string? why, string equivalenceClass)
    {
        string words = SilverMaking.SelectMemories.Words + "\nTell it kindly.";
        var (commands, now, store) = (new List<string>(), Now, new KeptAsks());
        IReadOnlyList<KustoRow> Turns() => KustoTable.Read(System.Text.Json.JsonSerializer.Serialize(new[] { new { FrameType = "DataTable", TableKind = "PrimaryResult",
            Columns = new[] { "At", "Prompt", "Response" }.Select(name => new { ColumnName = name }),
            Rows = new[] { new object[] { Now.AddMinutes(-2).ToString("O"), "Make Find kinder.", "It would say:\n" + words }, [Now.ToString("O"), "Yes, save it.", ""] }.Take(now > Now ? 2 : 1) } }));
        var tools = new maas.Functions.PromptTools((query, _) => System.Threading.Tasks.Task.FromResult(query == ApprovedWording.Query("a1b2") ? Turns() : PromptRows(1, "deploy")),
            (command, _) => { commands.Add(command); return System.Threading.Tasks.Task.CompletedTask; }, _ => System.Threading.Tasks.Task.FromResult<System.Func<ModelJob, (string, string?)>>(_ => ("Small", "claude-haiku-5-5")), () => now,
            delay: (wait, _) => { now += wait; return System.Threading.Tasks.Task.CompletedTask; });
        var press = new OwnerPress(store, () => now, new Dictionary<string, System.Func<System.Text.Json.Nodes.JsonObject, System.Threading.CancellationToken, System.Threading.Tasks.Task<System.Text.Json.Nodes.JsonNode?>>> { ["set_prompt"] = tools.SetAsync });
        System.Text.Json.Nodes.JsonObject Asked() => new() { ["name"] = "Find", ["words"] = words, ["userId"] = "a1b2" };
        await press.AskAsync("set_prompt", Asked(), default);

        var body = Asked();
        body["personSaid"] = quote;
        if (besides is not null)
            body[besides] = false;
        var answer = (await tools.SetFromChatAsync(press, body, default))!;

        Assert.True((saved, waiting, why) == (commands.Count, store.Asks.Count, answer["whyNotTheYes"]?.GetValue<string>()), $"{equivalenceClass}: {answer.ToJsonString()[..200]}");
        Assert.All(store.Asks.Values, ask => Assert.DoesNotContain("personSaid", ask, System.StringComparison.Ordinal));
        if (saved > 0)
            Assert.Equal(("eve", "You said: \"Yes, save it.\""), (answer["history"]![0]!["savedBy"]!.GetValue<string>(), answer["history"]![0]!["because"]!.GetValue<string>()));
    }

    // pe's pass saves a prompt's new words with what she said of them and nothing else, and only what she passed: without this a chat's own words would go in unread, or hers would be kept from going in.
    [Theory]
    [InlineData("{}", "pe passed it, tried on 12 turns: 11 right, one owner guessed. Kinder", "her pass, whole")]
    [InlineData("""{"turns":1,"because":null}""", "pe passed it, tried on 1 turn: 11 right, one owner guessed.", "one turn, and no reason besides")]
    [InlineData("""{"reviewedBy":null,"verdict":null,"tried":null,"turns":null}""", PromptReview.NoReview, "no review")]
    [InlineData("""{"reviewedBy":"eve"}""", "reviewedBy is pe", "passed by whoever wrote it")]
    [InlineData("""{"verdict":"Turned Back"}""", PromptReview.NotPassed, "turned back")]
    [InlineData("""{"verdict":null}""", PromptReview.NotPassed, "no verdict")]
    [InlineData("""{"tried":null}""", "tried says what", "nothing tried")]
    [InlineData("""{"turns":0}""", "tried says what", "tried on no turn")]
    [InlineData("""{"readVersion":null}""", "readVersion is the version", "no word of what she read it against")]
    [InlineData("""{"readVersion":4}""", "changed since you read it", "changed since she read it")]
    [InlineData("""{"inUse":true}""", PromptReview.WordsAlone, "a switch sent along")]
    [InlineData("""{"tier":"Silver Chunk"}""", "waits", "a prompt eve does not have")]
    [InlineData("""{"words":null,"inUse":true}""", "waits", "a switch alone")]
    public async System.Threading.Tasks.Task A_chat_saves_the_words_pe_passed(string changed, string told, string equivalenceClass)
    {
        var (commands, store, lines) = (new List<string>(), new KeptAsks(), new List<string>());
        var tools = new maas.Functions.PromptTools((_, _) => System.Threading.Tasks.Task.FromResult(PromptRows(1, "deploy")), (command, _) => { commands.Add(command); return System.Threading.Tasks.Task.CompletedTask; },
            _ => System.Threading.Tasks.Task.FromResult<System.Func<ModelJob, (string, string?)>>(_ => ("Small", "claude-haiku-5-5")), () => Now, say: lines.Add);
        var press = new OwnerPress(store, () => Now, new Dictionary<string, System.Func<System.Text.Json.Nodes.JsonObject, System.Threading.CancellationToken, System.Threading.Tasks.Task<System.Text.Json.Nodes.JsonNode?>>> { ["set_prompt"] = tools.SetAsync });
        var body = new System.Text.Json.Nodes.JsonObject { ["name"] = "Find", ["words"] = SilverMaking.SelectMemories.Words + "\nTell it kindly.", ["userId"] = "a1b2", ["because"] = "Kinder",
            ["reviewedBy"] = "pe", ["verdict"] = "passed", ["tried"] = "11 right, one owner guessed.", ["turns"] = 12, ["readVersion"] = 1 };
        foreach (var (field, value) in System.Text.Json.Nodes.JsonNode.Parse(changed)!.AsObject().ToList())
            if (value is null) body.Remove(field); else body[field] = value.DeepClone();

        var answer = (await tools.SetFromChatAsync(press, body, default))!;

        bool saved = told.StartsWith("pe passed", System.StringComparison.Ordinal), waits = told == "waits";
        Assert.True((saved ? 1 : 0, saved ? 1 : 0, waits ? 1 : 0) == (commands.Count, lines.Count, store.Asks.Count), $"{equivalenceClass}: {answer.ToJsonString()}");
        if (saved)
            Assert.Equal(("eve", told), (answer["history"]![0]!["savedBy"]!.GetValue<string>(), answer["history"]![0]!["because"]!.GetValue<string>()));
        else if (!waits)
            Assert.Contains(told, answer["message"]!.GetValue<string>(), System.StringComparison.Ordinal);
        Assert.All(store.Asks.Values, ask => Assert.DoesNotContain("reviewedBy", ask, System.StringComparison.Ordinal));
    }

    private const string TrySaid = "I took Rex to the lake because he was restless.";

    // try_prompts over a model that answers each prompt the same way every time, keeping what it was asked; a reply given here by the prompt's name is said instead, and "refused" fails the call.
    private static maas.Functions.TryPrompts Trier(List<(string Prompt, string Words)> asked, Dictionary<string, string>? replies = null, string[]? words = null, string near = "")
        => new((query, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<KustoRow>>(near.Length > 0 && query.Contains("OwnVector", System.StringComparison.Ordinal) ? KustoTable.Read(near) : query == NodeMaking.WordsOfQuery(TrySaid) ? KustoTable.Read(WordRows(words ?? [])) : []), _ => System.Threading.Tasks.Task.FromResult<IReadOnlyList<PromptTable.Version>>([]),
            _ => System.Threading.Tasks.Task.FromResult<System.Func<ModelJob, (string, string?)>>(_ => ("Small", "claude-haiku-5-5")),
            _ => System.Threading.Tasks.Task.FromResult(new CostRateTable([new CostRate("claude-haiku-5-5", System.DateTimeOffset.UnixEpoch, 1m, 2m, 0.1m, 5m)])),
            async (_, _, words, given, _) =>
            {
                await System.Threading.Tasks.Task.Yield();
                string prompt = PromptTable.All.FirstOrDefault(kept => kept.Prompt.For("the person").Sent == words)?.Prompt.Name ?? "Unsaved";
                lock (asked)
                    asked.Add((prompt, words));
                string reply = replies?.GetValueOrDefault(prompt) ?? prompt switch
                {
                    "Real-Time Chunk" => "fact: Alex says Rex went to the lake\njoke: Alex says Rex drove",
                    "Select Memories" => """{"memories":[{"about":"the lake","turns":["T1"]},{"about":"driving","turns":["T1"],"dropped":"joke"}]}""",
                    "Write Memory" or "Rewrite Memory" or "Unsaved" => """{"memories":[{"id":"M1","memory":"Rex went to the lake.","kind":"fact","turns":["T1"],"chunks":["C1"],"proof":[{"says":"went","words":"I took Rex to the lake"}]}]}""",
                    "Judge Words" => """{"wrong":[{"number":2,"why":"filler"}]}""",
                    "Group Words" => """{"nodes":[{"words":"rex","type":"animal","numbers":[2]}]}""",
                    _ => """{"memories":[]}""",
                };
                return reply == "refused" ? new maas.Functions.TryPrompts.Reply("", "overloaded") : new maas.Functions.TryPrompts.Reply(reply, "", 1000, 100, 500, 200);
            }, (texts, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<maas.Functions.TextEmbedding>>(texts.Select(_ => new maas.Functions.TextEmbedding([0.1, 0.2], string.Empty)).ToList()), () => Now);

    private static string WordRows(string[] words) => $$"""{"Tables":[{"TableName":"T","Columns":[{"ColumnName":"NodeId"}],"Rows":[{{string.Join(",", words.Select(word => $"[\"{word}\"]"))}}]}]}""";

    private static readonly IReadOnlyList<TinNaming.Offered> TinOffered = [new(1, "Marigold", ChunkTiers.Gold, "object", ["boat"]), new(2, "lake", ChunkTiers.Silver, "place", [])];

    // A reply is read a name to a line, a number only as the node offered by it, or a small model's slip would put a memory under a thing nobody named.
    [Theory]
    [InlineData("Rex\nlake", "Rex, lake")] // names alone
    [InlineData("- #1\n#2 lake.", "Marigold*, lake*")] // picked by number, with what a model adds around it
    [InlineData("#9\nRex", "Rex")] // a number nothing was offered by
    [InlineData("401\n401", "401")] // a thing called by a number, said twice
    [InlineData("NONE", "")] // nothing to name
    [InlineData("Rex is a dog's name here, so it is one thing to look for: the dog.\nRex", "Rex")] // a model talking first
    public void A_reply_is_read_as_names_and_picked_nodes(string reply, string named)
        => Assert.Equal(named, string.Join(", ", TinNaming.Read(reply, TinOffered).Select(each => each.Name + (each.Picked is null ? "" : "*"))));

    // Each way is shown its own lists alone and told how to use them, a list's wait is added to the call's, and one failed call leaves the others standing.
    [Fact]
    public async System.Threading.Tasks.Task Tin_node_is_tried_every_way_at_once()
    {
        const string said = "Is Marigold at the lake?";
        var asked = new List<(string Words, string Given)>();
        var trier = new maas.Functions.TryTinNode(
            (query, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<KustoRow>>(query.Contains("let Golds", System.StringComparison.Ordinal)
                ? KustoTable.Read("""{"Tables":[{"TableName":"T","Columns":[{"ColumnName":"Words"},{"ColumnName":"Tier"},{"ColumnName":"Type"},{"ColumnName":"Names"}],"Rows":[["Marigold",0,"object",["boat"]]]}]}""") : []),
            (query, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<System.Text.Json.Nodes.JsonObject>>(query == RecallQueries.ParseNouns(said) ? [new() { ["Noun"] = "lake" }]
                : query.Contains("let AllNodes", System.StringComparison.Ordinal) ? [new() { ["Word"] = 1, ["Node"] = "pond", ["Tier"] = 1, ["Score"] = 0.8 }] : []),
            _ => System.Threading.Tasks.Task.FromResult<IReadOnlyList<PromptTable.Version>>([]), _ => System.Threading.Tasks.Task.FromResult<System.Func<ModelJob, (string, string?)>>(_ => ("Small", "claude-haiku-5-5")),
            _ => System.Threading.Tasks.Task.FromResult(new CostRateTable([new CostRate("claude-haiku-5-5", System.DateTimeOffset.UnixEpoch, 1m, 2m, 0.1m, 5m)])),
            (_, _, words, given, _) =>
            {
                lock (asked)
                    asked.Add((words, given));
                bool nodes = given.Contains("#1 Marigold (also boat), object", System.StringComparison.Ordinal), maybes = given.Contains("Maybes: lake", System.StringComparison.Ordinal);
                return System.Threading.Tasks.Task.FromResult(nodes && maybes ? new maas.Functions.TryPrompts.Reply("", "overloaded") : new maas.Functions.TryPrompts.Reply(nodes ? "#1" : maybes ? "Marigold\nlake" : "Marigold", "", 1000, 0, 0, 10));
            },
            (texts, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<maas.Functions.TextEmbedding>>(texts.Select(_ => new maas.Functions.TextEmbedding([0.1, 0.2], string.Empty)).ToList()), _ => System.Threading.Tasks.Task.FromResult(KnownNodeTypes.BuiltWith));

        var answer = await trier.RunAsync(new() { ["userId"] = "a1b2", ["prompt"] = said, ["nodeScore"] = 0.7 }, default);

        Assert.Equal(["Dictionaries: lake", "Tin Node Alone: Marigold", "Tin Node, Dictionaries Joined After: Marigold, lake", "Tin Node Shown Dictionaries: Marigold, lake", "Tin Node Shown Their Nodes: Marigold picked", "Tin Node Shown Both: overloaded"],
            answer["ways"]!.AsArray().Select(way => $"{way!["way"]}: {string.Join(", ", way["things"]!.AsArray().Select(thing => $"{thing!["name"]}{(thing["picked"]!.GetValue<bool>() ? " picked" : "")}"))}{way["error"]}"));
        Assert.Equal(4, asked.Count);
        Assert.All(asked, call => Assert.Equal((call.Given.Contains("Maybes:", System.StringComparison.Ordinal), call.Given.Contains("Talked about before:", System.StringComparison.Ordinal)),
            (call.Words.Contains("\"Maybes\"", System.StringComparison.Ordinal), call.Words.Contains("\"Talked about before\"", System.StringComparison.Ordinal))));
        // As a turn is given them it is asked once, shown nothing beside the words.
        var (names, _) = await trier.NamesAsync(new() { ["userId"] = "a1b2" }, default);
        Assert.Equal(["Marigold"], (await names!(said, "", default))!.Names);
        Assert.Equal($"Said now: \"{said}\"", asked[^1].Given);
        Assert.NotNull((await trier.NamesAsync(new() { ["unsaved"] = """{"Find":"words"}""" }, default)).Refused);
        asked.RemoveAt(asked.Count - 1);
        // Words that can't be read back are refused before any model is paid.
        Assert.True((await trier.RunAsync(new() { ["userId"] = "a1b2", ["prompt"] = said, ["unsaved"] = """{"Find":"words"}""" }, default))["refused"]!.GetValue<bool>());
        Assert.Equal(4, asked.Count);
    }

    // A try as the page makes one: each ask hands back every reply so far, until it is done.
    private static async System.Threading.Tasks.Task<(System.Text.Json.Nodes.JsonObject Answer, int Asks)> TryAsync(maas.Functions.TryPrompts trier, string said, string unsaved = "{}", string replies = "[]")
    {
        for (int asks = 1; ; asks++)
        {
            var answer = (await trier.RunAsync(new System.Text.Json.Nodes.JsonObject { ["userId"] = "a1b2", ["said"] = said, ["unsaved"] = unsaved, ["replies"] = replies }, default))!.AsObject();
            if (answer["done"]!.GetValue<bool>() || asks == 20)
                return (answer, asks);
            replies = answer["calls"]!.ToJsonString();
        }
    }

    private static string Tried(System.Text.Json.Nodes.JsonObject answer) => string.Join(", ", answer["calls"]!.AsArray().Select(call => call!["prompt"]!.GetValue<string>()));

    // One step of the tiers an ask, so each shows as it ends, no call made twice, and the Silver at the end names its Bronze, a joke left out, and the words it rests on.
    [Fact]
    public async System.Threading.Tasks.Task A_try_goes_a_step_an_ask_and_calls_no_prompt_twice()
    {
        var asked = new List<(string Prompt, string Words)>();
        var (answer, asks) = await TryAsync(Trier(asked), TrySaid);

        Assert.Equal("Real-Time Chunk, Select Memories, Write Memory, Check Details, Check Claims", Tried(answer));
        Assert.Equal(5, asked.Count);
        Assert.InRange(asks, 4, 6); // both checks can end within one ask, or the slower be left to the next
        Assert.Equal("""[{"memory":"Rex went to the lake.","kind":"statement","bronze":["Alex says Rex went to the lake"],"words":["I took Rex to the lake"]}]""", answer["silver"]!.ToJsonString());
        Assert.Equal(PromptTable.All.Where(kept => kept.InUse && kept.Tier.Tried).Select(kept => kept.Prompt.Name), answer["prompts"]!.AsArray().Select(prompt => prompt!["name"]!.GetValue<string>()));
        // 400 tokens read fresh, 100 written to the cache, 500 read from it and 200 written.
        Assert.All(answer["calls"]!.AsArray(), call => Assert.Equal(0.00165m, call!["cost"]!.GetValue<decimal>()));
        Assert.Contains(TrySaid, answer["calls"]![0]!["given"]!.GetValue<string>(), System.StringComparison.Ordinal);
    }

    // What of a reply the page draws as memories, read as eve reads it, and what is left to show in plain words.
    [Theory]
    [InlineData("Real-Time Chunk", "fact: Rex swam\njoke: Rex drove", "statement:Rex swam|figurative:Rex drove", "", "Bronze's lines, a joke among them, and nothing called a fact")]
    [InlineData("Real-Time Chunk", "NONE", "", "NONE", "Bronze that kept nothing")]
    [InlineData("Select Memories", """{"memories":[{"about":"the lake","turns":["T1"]}]}""", "", """{"memories":[{"about":"the lake","turns":["T1"]}]}""", "a matter with no words yet")]
    [InlineData("Write Memory", """{"memories":[{"id":"M1","memory":"Rex swam.","kind":"plan"},{"id":"M2","dropped":"missing key fact"}]}""", "plan:Rex swam.", """{"memories":[{"id":"M2","dropped":"missing key fact"}]}""", "one written and one dropped")]
    [InlineData("Check Claims", """{"memories":[{"id":"M1","memory":"Rex swam.","refused":"a plan"}]}""", "", """{"memories":[{"id":"M1","memory":"Rex swam.","refused":"a plan"}]}""", "one turned down, its words copied back")]
    [InlineData("Write Memory", "no JSON", "", "no JSON", "a reply that can't be read")]
    [InlineData("Judge Words", """{"wrong":[]}""", "", """{"wrong":[]}""", "a tier that makes no memory")]
    public void A_trys_memories_are_told_from_the_rest_of_a_reply(string prompt, string reply, string chunks, string rest, string equivalenceClass)
    {
        var shown = PromptTrial.Shown(new PromptTrial.Call("k", prompt, "", reply, "", 0m, 1), PromptTable.Named(prompt, [])!.Tier);

        Assert.Equal((chunks, rest, equivalenceClass), (string.Join("|", shown["chunks"]!.AsArray().Select(chunk => $"{chunk!["kind"]}:{chunk["words"]}")), shown["rest"]!.GetValue<string>(), equivalenceClass));
    }

    // Silver Node's prompts follow Silver's, over the words the graph would take, and are tried though no memory was made of them.
    [Theory]
    [InlineData(null, "Real-Time Chunk, Select Memories, Write Memory, Check Details, Check Claims, Judge Words, Group Words", "lake:other:Alex says Rex went to the lake|rex:animal:Alex says Rex went to the lake", "way:filler", "a memory and its nodes")]
    [InlineData("""{"memories":[]}""", "Real-Time Chunk, Select Memories, Judge Words, Group Words", "lake:other:Alex says Rex went to the lake|rex:animal:Alex says Rex went to the lake", "way:filler", "nothing worth a memory")]
    public async System.Threading.Tasks.Task A_try_goes_on_to_the_graph(string? find, string tried, string nodes, string wrong, string equivalenceClass)
    {
        var (answer, _) = await TryAsync(Trier([], find is null ? null : new() { ["Select Memories"] = find }, ["lake", "way", "rex"]), TrySaid);

        Assert.True(tried == Tried(answer), $"{equivalenceClass}: {Tried(answer)}");
        Assert.Equal(nodes, string.Join("|", answer["graph"]!["nodes"]!.AsArray().Select(node => $"{node!["words"]}:{node["type"]}:{string.Join(",", node["bronze"]!.AsArray())}").Order()));
        Assert.Equal(wrong, string.Join("|", answer["graph"]!["wrong"]!.AsArray().Select(word => $"{word!["word"]}:{word["why"]}")));
        // What each prompt did is told beside the calls, in the words a kept turn's steps are told in.
        Assert.Equal((find is null ? "Select Memories Added, Select Memories Dropped, Write Memory Written, Check Details Passed, Check Claims Passed" : "Select Memories Found Nothing") + ", Judge Words Dropped, Group Words Passed",
            string.Join(", ", answer["steps"]!.AsArray().Select(step => $"{step!["prompt"]} {step["outcome"]}")));
    }

    // Gold's prompts come last, over the memories the person has close to the one just tried, and show what would be joined with nothing kept.
    [Fact]
    public async System.Threading.Tasks.Task A_try_ends_in_the_Gold_it_would_make()
    {
        const string Near = """{"Tables":[{"TableName":"T","Columns":[{"ColumnName":"Tier"},{"ColumnName":"MemoryId"},{"ColumnName":"Chunk"},{"ColumnName":"Kind"},{"ColumnName":"Who"},{"ColumnName":"Score"}],"Rows":[["Silver","s1","Alex took Rex to the lake in May.","fact","a1b2",0.9]]}]}""";
        var (answer, _) = await TryAsync(Trier([], new() { ["Marry Duplicates"] = """{"gold":{"sources":["M1","M2"],"memory":"Alex takes Rex to the lake.","kind":"fact"}}""", ["Improve Language"] = """{"gold":{}}""" }, near: Near), TrySaid);

        Assert.EndsWith("Check Claims, Marry Duplicates, Improve Language", Tried(answer), System.StringComparison.Ordinal);
        var one = answer["gold"]!["memories"]!.AsArray().Single()!;
        Assert.Equal(("Joined with 1", "Alex takes Rex to the lake.", "s1,try"), (one["message"]!.GetValue<string>(), one["gold"]!["memory"]!.GetValue<string>(), string.Join(",", one["gold"]!["silverIds"]!.AsArray().Select(id => id!.GetValue<string>()).Order(System.StringComparer.Ordinal))));

        var (alone, _) = await TryAsync(Trier([]), TrySaid);
        Assert.Equal("Nothing is left beside it, and no prompt in use names what it is of.", alone["gold"]!["memories"]![0]!["message"]!.GetValue<string>());
    }

    // Words not saved run in place of the saved ones, on the very replies the saved ones were given up to there, so what differs is what the change did.
    [Fact]
    public async System.Threading.Tasks.Task Unsaved_words_are_tried_on_the_same_replies()
    {
        var asked = new List<(string Prompt, string Words)>();
        var (saved, _) = await TryAsync(Trier(asked), TrySaid);
        asked.Clear();
        string words = SilverMaking.WriteMemory.Words + "\nWrite it short.";
        // The page gives every step of both the same time; Now stands still here.
        var (answer, _) = await TryAsync(Trier(asked), TrySaid, new System.Text.Json.Nodes.JsonObject { ["write"] = words }.ToJsonString(), saved["calls"]!.ToJsonString());

        Assert.Equal([("Unsaved", (SilverMaking.WriteMemory with { Words = words }).For("the person").Sent)], asked);
        Assert.Equal(["Write Memory"], answer["prompts"]!.AsArray().Where(prompt => prompt!["unsaved"]!.GetValue<bool>()).Select(prompt => prompt!["name"]!.GetValue<string>()));
    }

    // Where a try stops, it says why in words and shows what was asked before it.
    [Theory]
    [InlineData("ok", null, null, "", "Too little was said", "words no turn would be asked about")]
    [InlineData(TrySaid, "Real-Time Chunk", "joke: Alex says Rex drove", "Real-Time Chunk", "Bronze kept nothing", "only a joke")]
    [InlineData(TrySaid, "Real-Time Chunk", "refused", "Real-Time Chunk", "overloaded", "a call that fails")]
    [InlineData(TrySaid, "Select Memories", """{"memories":[]}""", "Real-Time Chunk, Select Memories", "nothing worth a memory", "nothing worth remembering")]
    [InlineData(TrySaid, "Select Memories", "no JSON", "Real-Time Chunk, Select Memories, Select Memories", "could not be read", "a reply that can't be read, asked for twice as a real run does")]
    [InlineData(TrySaid, "Check Claims", """{"memories":[{"id":"M1","refused":"a plan"}]}""", "Real-Time Chunk, Select Memories, Write Memory, Check Details, Check Claims, Rewrite Memory", "passed its checks", "a memory refused and not mended")]
    public async System.Threading.Tasks.Task A_try_says_why_it_made_nothing(string said, string? prompt, string? reply, string tried, string says, string equivalenceClass)
    {
        var (answer, _) = await TryAsync(Trier([], prompt is null ? null : new() { [prompt] = reply! }), said);

        Assert.True(tried == Tried(answer), $"{equivalenceClass}: {Tried(answer)}");
        Assert.True(answer["message"]!.GetValue<string>().Contains(says, System.StringComparison.Ordinal) && answer["silver"]!.AsArray().Count == 0, $"{equivalenceClass}: {answer["message"]}");
    }

    // What can't be tried is refused before any model is asked, so it costs nothing.
    [Theory]
    [InlineData(" ", "{}", "Type something", "nothing typed")]
    [InlineData(TrySaid, "{\"Judge\":\"New\"}", "Judge is not one of the prompts a try runs", "a prompt that makes no memory")]
    [InlineData(TrySaid, "{\"Real-Time Chunk\":\"New\"}", "Not tried: eve reads the reply by certain words", "words whose reply eve could not read")]
    [InlineData(TrySaid, "[]", "not a JSON object", "unsaved words in no shape eve knows")]
    public async System.Threading.Tasks.Task What_cant_be_tried_is_refused_before_a_call(string said, string unsaved, string says, string equivalenceClass)
    {
        var asked = new List<(string Prompt, string Words)>();
        var (answer, _) = await TryAsync(Trier(asked), said, unsaved);

        Assert.True(asked.Count == 0 && answer["refused"]!.GetValue<bool>() && answer["message"]!.GetValue<string>().Contains(says, System.StringComparison.Ordinal), $"{equivalenceClass}: {answer["message"]}");
    }

    // set_model writes one row for a real change to a job and a size eve knows, and refuses anything else without writing.
    [Theory]
    [InlineData("Re-Chunk", "medium", true, "a job by its name and a size in any case")]
    [InlineData("modelRechunk", "Small", false, "the size it already runs on")]
    [InlineData("Answer", "Large", false, "a job that is not chosen here")]
    [InlineData("Judge", "Medium", false, "the judge at the size it is held to until one is chosen")]
    [InlineData("Re-Chunk", "Sonnet", false, "a model named where a size is asked for")]
    public async System.Threading.Tasks.Task A_model_is_saved_only_for_a_job_and_a_size_eve_knows(string job, string size, bool saved, string equivalenceClass)
    {
        var commands = new List<string>();
        var tools = new maas.Functions.JobModelTools((_, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<KustoRow>>([]),
            (command, _) => { commands.Add(command); return System.Threading.Tasks.Task.CompletedTask; }, maas.Functions.EvaluationTools.EmbeddedCatalog(), _ => "claude-haiku-5-5", () => Now);

        var answer = (await tools.SetAsync(new System.Text.Json.Nodes.JsonObject { ["job"] = job, ["size"] = size }, default))!;

        Assert.True(saved == (bool)answer["saved"]!, equivalenceClass);
        Assert.True(commands.Count == (saved ? 1 : 0), equivalenceClass);
        Assert.True(!saved || commands[0].Contains("\"modelRechunk\", \"Medium\"", System.StringComparison.Ordinal), equivalenceClass);
    }

    // The judge runs what its size's family holds judges to and never that family's newest, so a score made today can be held beside an old one.
    [Theory]
    [InlineData("", "claude-sonnet-5-5", "Medium", "none chosen")]
    [InlineData("Medium", "claude-sonnet-5-5", "Medium", "the size it was held at")]
    [InlineData("Large", "claude-opus-5-5", "Large", "a bigger one, held too")]
    [InlineData("Small", "claude-haiku-5-5", "Small", "a family that holds none, its newest")]
    public void The_judge_runs_the_model_its_size_is_held_to(string size, string model, string shown, string equivalenceClass)
    {
        var choices = size.Length == 0 ? new Dictionary<string, JobModels.Choice>() : new() { [JobModels.Judge.Id] = new JobModels.Choice(size, Now, "a1b2") };

        Assert.True((shown, model) == JobModels.RunsOn(JobModels.Judge, choices, maas.Functions.EvaluationTools.EmbeddedCatalog(), _ => "never asked"), equivalenceClass);
    }

    // set_dictionary_words writes the asking person's own words lowercased and once each, takes one out by a later row, and writes nothing for a phrase, for no
    // word, or for nobody, since a dictionary is one person's.
    [Theory]
    [InlineData("""{"userId":"person-1","words":["Rchapter","rchapter "]}""", "\"rchapter\", true", "Added: rchapter", "a word however it is typed")]
    [InlineData("""{"userId":"person-1","words":["zorb"],"kept":false}""", "\"zorb\", false", "Removed: zorb", "a word taken out")]
    [InlineData("""{"userId":"person-1","words":["two words"]}""", null, "Not saved: \"two words\" is not one word of at most 60 characters.", "a phrase")]
    [InlineData("""{"userId":"person-1","words":[]}""", null, "No word was given.", "no word")]
    [InlineData("""{"words":["zorb"]}""", null, "A dictionary is a person's own, and nobody is signed in.", "nobody signed in")]
    public async System.Threading.Tasks.Task A_dictionary_is_changed_by_its_own_person(string body, string? row, string message, string equivalenceClass)
    {
        var commands = new List<string>();
        var tools = new maas.Functions.DictionaryWords((_, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<KustoRow>>([]),
            (command, _) => { commands.Add(command); return System.Threading.Tasks.Task.CompletedTask; }, () => Now);
        var answer = (await tools.SetAsync(System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject(), default))!;

        Assert.True(message == (string?)answer["message"], $"{equivalenceClass}: {answer["message"]}");
        Assert.True(row is null ? commands.Count == 0 : commands.Single().Split("\"person-1\", " + row).Length == 2, equivalenceClass);
    }

    // set_assistant_name saves the asking person's own name, a blank one being eve again, and refuses one too long without writing anything.
    [Theory]
    [InlineData("Hal", true, "a name within the limit")]
    [InlineData("  ", true, "a blank name, eve again")]
    [InlineData("A name far longer than any limit", false, "a name past 24 characters")]
    public async System.Threading.Tasks.Task The_assistant_name_is_the_asking_persons_own(string name, bool saved, string equivalenceClass)
    {
        var commands = new List<string>();
        var tools = new maas.Functions.ConfigureTools((_, _) => System.Threading.Tasks.Task.FromResult<IReadOnlyList<KustoRow>>([]),
            (command, _) => { commands.Add(command); return System.Threading.Tasks.Task.CompletedTask; });
        var answer = (await tools.SetAssistantNameAsync(new System.Text.Json.Nodes.JsonObject { ["name"] = name, ["userId"] = "person-1" }, default))!;

        Assert.True(saved == (bool)answer["saved"]!, equivalenceClass);
        Assert.True(saved == (commands.Count == 1 && commands[0].Contains("\"person-1\"", System.StringComparison.Ordinal)), equivalenceClass);
    }
}
