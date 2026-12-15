using System.Collections.Generic;
using maas.Data;
using maas.Providers;
using maas.Deploy;
using Xunit;

namespace maas.Tests;

// Exercises Configure settings and the observable group labels through their runtime models.
public sealed class ConfigureTabTests
{
    // Times show in Central until another zone is chosen, and a chosen zone is kept.
    [Fact]
    public void TheDisplayTimeZoneDefaultsToCentral()
    {
        var values = new Dictionary<string, string>();
        var configure = new ConfigureSettingsStore(
            read: key => values.TryGetValue(key, out string? value) ? value : null,
            write: (key, value) => values[key] = value);

        Assert.Equal("America/Chicago", configure.DisplayTimeZone);

        var saved = configure.SaveDisplayTimeZone("UTC");

        Assert.True(saved.Accepted);
        Assert.Equal("UTC", configure.DisplayTimeZone);
    }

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

    // ---- THE SPEAKER'S TIME ZONE --------------------------------------------------------------------
    //
    // "tonight" is a wall clock, not an instant, so the Analyze function needs the speaker's zone. It is a
    // setting sent with each turn, because Analyze cannot read the speaker's zone off its own clock.

    // The speaker's zone starts as this computer's and is saved only once chosen, so a move is followed until a zone is set.
    [Fact]
    public void TheSpeakerTimeZoneOpensOnThisComputerAndRoundTripsOnceChosen()
    {
        var values = new Dictionary<string, string>();
        var store = new ConfigureSettingsStore(
            read: key => values.TryGetValue(key, out string? v) ? v : null,
            write: (key, value) => values[key] = value);

        // NOTHING STORED IS NOT A BLANK BOX: the box opens on the zone this PC is in, because a zone
        // nobody has answered is still a zone the function has to be given.
        Assert.Equal(SpeakerTimeZoneSettings.FromThisComputer(), store.SpeakerTimeZone);
        Assert.Equal(store.SpeakerTimeZone, store.SpeakerTimeZoneText);
        Assert.DoesNotContain(ConfigureSettingsStore.SpeakerTimeZoneKey, values.Keys);

        Assert.True(store.SaveSpeakerTimeZone("  America/Denver  ").Accepted);
        Assert.Equal("America/Denver", store.SpeakerTimeZone);
        Assert.Equal("America/Denver", values[ConfigureSettingsStore.SpeakerTimeZoneKey]);

        Assert.True(store.SaveSpeakerTimeZone("UTC").Accepted);
        Assert.Equal("UTC", store.SpeakerTimeZone);
    }

    // The header's name is eve until one is chosen, a blank box goes back to eve, and a name too long for the header is refused.
    [Fact]
    public void TheAssistantNameIsMaasUntilChosenAndBlankGoesBackToMaas()
    {
        var values = new Dictionary<string, string>();
        var store = new ConfigureSettingsStore(
            read: key => values.TryGetValue(key, out string? v) ? v : null,
            write: (key, value) => values[key] = value);

        Assert.Equal("eve", store.AssistantName);
        Assert.True(store.SaveAssistantName("  Ada  ").Accepted);
        Assert.Equal("Ada", store.AssistantName);
        Assert.False(store.SaveAssistantName(new string('a', ConfigureSettingsStore.MostAssistantNameCharacters + 1)).Accepted);
        Assert.Equal("Ada", store.AssistantName);
        Assert.True(store.SaveAssistantName("   ").Accepted);
        Assert.Equal("eve", store.AssistantName);
    }

    // A zone that is not an identifier is refused with an example, and the last good zone stands.
    [Fact]
    public void ASpeakerTimeZoneThatIsNotAnIdentifierIsRefusedAndTheLastGoodOneStands()
    {
        var values = new Dictionary<string, string>();
        var store = new ConfigureSettingsStore(
            read: key => values.TryGetValue(key, out string? v) ? v : null,
            write: (key, value) => values[key] = value);

        Assert.True(store.SaveSpeakerTimeZone("Europe/London").Accepted);

        var refused = store.SaveSpeakerTimeZone("Mountain Standard Time");

        Assert.False(refused.Accepted);
        Assert.Contains("America/Denver", refused.Reason, StringComparison.Ordinal);
        Assert.Equal("Europe/London", store.SpeakerTimeZone);

        Assert.False(store.SaveSpeakerTimeZone("   ").Accepted);
        Assert.Equal("Europe/London", store.SpeakerTimeZone);
    }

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

    // Concurrent Deploys has a default and a bound, so a typed value cannot run Deploy with no rows or with too many at once.
    [Theory]
    [InlineData(null, true, DeployConcurrency.DefaultSteps)] // nothing stored: the default stands
    [InlineData("6", true, 6)] // a value inside the bounds is kept
    [InlineData("0", false, DeployConcurrency.DefaultSteps)] // zero would start nothing, so it is refused
    [InlineData("9", false, DeployConcurrency.DefaultSteps)] // past the ceiling is refused rather than clamped
    public void DeployStepsAtOnceIsBoundedAndDefaults(string? typed, bool accepted, int expected)
    {
        var values = new Dictionary<string, string>();
        var store = new ConfigureSettingsStore(
            read: key => values.TryGetValue(key, out string? value) ? value : null,
            write: (key, value) => values[key] = value);

        if (typed is not null)
            Assert.Equal(accepted, store.SaveDeployParallelSteps(typed).Accepted);

        Assert.Equal(expected, store.DeployParallelSteps);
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

    // Saving the list price writes nothing and a negative price is refused, so only real edits are stored.
    [Fact]
    public void SavingAModelRateWritesOnlyAChangeAndRefusesANegativePrice()
    {
        var values = new Dictionary<string, string>();
        var store = new ConfigureSettingsStore(
            read: key => values.TryGetValue(key, out string? v) ? v : null,
            write: (key, value) => values[key] = value);

        Assert.True(store.SaveModelRate(Sonnet(), ModelRatePart.Output, "10.0", Edited).Accepted);
        Assert.Empty(values);

        Assert.False(store.SaveModelRate(Sonnet(), ModelRatePart.Output, "-10", Edited).Accepted);
        Assert.Empty(values);

        Assert.True(store.SaveModelRate(Sonnet(), ModelRatePart.Output, "12", Edited).Accepted);
        var saved = store.ModelRatesFor(DeployManifest.CatalogModels()).Single(setting => setting.Model.Model == Sonnet().Model);
        Assert.Equal((12m, Edited, true), (saved.Prices.OutputPerMillion, saved.LastUpdated, saved.IsEdited));
        Assert.Equal(new[] { ModelRateSettings.KeyFor(Sonnet().Model) }, values.Keys);
    }

    // The deploy reads the same prices Configure shows, so a stored edit reaches Model Rates through the context.
    [Fact]
    public void ConfiguredModelRatesReachTheDeployContext()
    {
        var values = new Dictionary<string, string>();
        var configure = new ConfigureSettingsStore(
            read: key => values.TryGetValue(key, out string? value) ? value : null,
            write: (key, value) => values[key] = value);
        Assert.True(configure.SaveModelRate(Sonnet(), ModelRatePart.Input, "2.5", Edited).Accepted);

        var context = DeployContextBuilder.Compose("tenant", "subscription", "20260101-000000", NothingDeclared(), null, null, configure);

        var sonnet = context.ModelRates!.Single(setting => setting.Model.Model == Sonnet().Model);
        Assert.Equal((2.5m, Edited), (sonnet.Prices.InputPerMillion, sonnet.LastUpdated));
        Assert.Equal(DeployManifest.CatalogModels().Select(model => model.Model), context.ModelRates!.Select(setting => setting.Model.Model));
    }

    // An edit stored under the key used before the rename still reads, and the next change writes the current key.
    [Fact]
    public void AModelRateStoredUnderTheLegacyKeyStillReadsAndTheNextEditMovesIt()
    {
        var values = new Dictionary<string, string>
        {
            [ModelRateSettings.LegacyKeyFor(Sonnet().Model)] = ModelRateSettings.Format(new ModelRatePrices(2.25m, 2.5m, 0.2m, 10m), Edited),
        };
        var store = new ConfigureSettingsStore(
            read: key => values.TryGetValue(key, out string? v) ? v : null,
            write: (key, value) => values[key] = value);

        var read = store.ModelRatesFor([Sonnet()]).Single();
        Assert.Equal((2.25m, Edited, true), (read.Prices.InputPerMillion, read.LastUpdated, read.IsEdited));

        Assert.True(store.SaveModelRate(Sonnet(), ModelRatePart.Output, "12", Edited).Accepted);
        var moved = ModelRateSettings.Read(Sonnet(), values[ModelRateSettings.KeyFor(Sonnet().Model)]);
        Assert.Equal((2.25m, 12m), (moved.Prices.InputPerMillion, moved.Prices.OutputPerMillion));
    }

    // The app has always answered with the model's default, which is to think, so its setting starts on.
    [Fact]
    public void TheAppsThinkingIsOnUntilTurnedOff()
    {
        var values = new Dictionary<string, string>();
        var store = new ConfigureSettingsStore(
            read: key => values.TryGetValue(key, out string? v) ? v : null,
            write: (key, value) => values[key] = value);

        Assert.Equal(ModelThinking.On, store.AppThinking);

        store.SaveAppThinking(false);
        Assert.Equal((ModelThinking.Off, "off"), (store.AppThinking, values[ConfigureSettingsStore.AppThinkingKey]));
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

    // The cards run cheapest to most expensive: output price first, then input, then the name, whatever order they arrive in.
    [Theory]
    [InlineData("Zed", 5, 9, "Abe", 10, 1, "Zed")] // the lower output price leads, even with the higher input price
    [InlineData("Abe", 10, 3, "Zed", 10, 2, "Zed")] // equal output: the lower input price leads
    [InlineData("Claude Sonnet 5.5", 10, 2, "Claude Sonnet 5", 10, 2, "Claude Sonnet 5")] // equal prices: the name decides
    public void TheCostsCardsRunCheapestFirst(string first, int firstOutput, int firstInput, string second, int secondOutput, int secondInput, string leads)
        => Assert.Equal(leads, ModelRateCards.CheapestFirst([Priced(first, firstOutput, firstInput), Priced(second, secondOutput, secondInput)])[0].Model.DisplayName);

    // A catalog date is a calendar date and prints as itself; an edit is a moment and prints in the display zone with its time.
    [Theory]
    [InlineData(false, "America/Chicago", "Last updated 2026-01-01")] // the catalog's 2026-01-01, not 2025-12-31 18:00 CST
    [InlineData(true, "America/Chicago", "Last updated 2026-10-19 09:30 CDT")] // an edit at 14:30:45 UTC, shown in Central
    public void LastUpdatedShowsTheCatalogDateAsADate(bool edited, string zone, string expected)
    {
        var setting = ModelRateSettings.Default(Sonnet() with { EffectiveFrom = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) });

        if (edited)
            setting = ModelRateSettings.Stamp(setting, ModelRatePart.Output, setting.Prices.OutputPerMillion + 1m, Edited);

        Assert.Equal(expected, ModelRateCards.LastUpdatedLine(setting, zone));
    }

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
    [InlineData("0", "none", "The cap is a count of past turns, so it must be from 1 to 20.")] // zero would switch memory off by another name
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

    // A share shows as a percent on Configure, since the owner reads them that
    // way.
    [Theory]
    [InlineData(0.3, "30%")] // a share on a step of five
    [InlineData(0.01, "1%")] // a value saved before the steps, shown as it is rather than rounded to a step
    [InlineData(1.0, "100%")] // the top of the range
    public void Configures_shares_read_as_percents(double share, string expected)
        => Assert.Equal(expected, SettingPercent.Text(share));

    // Turns Before saves only a count the walk back can reach.
    [Theory]
    [InlineData("2", "offsets", null)] // a count inside the range saves
    [InlineData("0", "alone", null)] // zero packs each turn alone, which is a choice rather than memory switched off
    [InlineData("6", "more", "The turns before are a count, so they must be from 0 to 5.")] // past the steps the query writes out
    [InlineData("two", "words", "\"two\" is not a whole number, so the turns before cannot be saved.")] // not a number
    public void TheTurnsBeforeSaveOnlyACountTheWalkCovers(string typed, string reason, string? expected)
        => Assert.Equal(expected, RecallPrecedingTurns.Problem(typed, reason, out _));

    // Nothing saved means none, so typing zero changes nothing; a saved count is read back as a whole number.
    [Fact]
    public void TheTurnsBeforeAreUnchangedAtZeroAndReadBackWhole()
    {
        Assert.True(RecallPrecedingTurns.IsUnchanged("0", null));
        Assert.False(RecallPrecedingTurns.IsUnchanged("1", null));
        var rows = KustoTable.Read("""[{"TableKind":"PrimaryResult","Columns":[{"ColumnName":"Timestamp","ColumnType":"datetime"},{"ColumnName":"Threshold","ColumnType":"real"},{"ColumnName":"Reason","ColumnType":"string"},{"ColumnName":"Source","ColumnType":"string"}],"Rows":[["2026-11-21T20:00:00Z",3.0,"saved on Pack, Configure","Alex"]]}]""");
        Assert.Equal(3, RecallPrecedingTurns.Read(rows)!.Count);
    }

    // With nothing saved the default is in force, so typing it again changes nothing, and a saved cap is appended as Enrich's Threshold.
    [Fact]
    public void ThePackedTurnCapIsUnchangedAtTheDefaultAndAppendsAsAThreshold()
    {
        Assert.True(RecallPackedTurns.IsUnchanged("5", live: null));
        Assert.False(RecallPackedTurns.IsUnchanged("3", live: null));
        Assert.True(RecallPackedTurns.IsUnchanged("3", new RecallPackedTurns.Version(3, null, "seed", "seed")));
        Assert.Contains("\"recallPackedTurns\"", RecallPackedTurns.AppendCommand(3, "fewer", DateTimeOffset.UnixEpoch));
        Assert.Contains("real(3)", RecallPackedTurns.AppendCommand(3, "fewer", DateTimeOffset.UnixEpoch));
    }

    // Eve's weight saves only a value in range with a reason.
    [Theory]
    [InlineData("0.5", "user first", null)] // a weight inside the range saves
    [InlineData("1.5", "eve first", "The weight is eve's share of a word's count, so it must be between 0.0 and 1.0.")] // above the user's own 1
    [InlineData("half", "words", "\"half\" is not a number, so the weight cannot be saved.")] // not a number
    public void TheEveWeightSavesOnlyAReasonedWeightInRange(string typed, string reason, string? expected)
        => Assert.Equal(expected, RecallEveWeight.Problem(typed, reason, out _));

    // The rarity bar and the pack deviations save only a value in their range, each as its own Heuristics row.
    [Theory]
    [InlineData("recallRarityBar", "0.95", null)]                                 // a near-exact bar saves
    [InlineData("recallRarityBar", "1.5", "The rarity bar must be from 0.0 to 1.0.")] // over a similarity's most
    [InlineData("recallPackDeviations", "4", "The pack deviations must be from 0.0 to 3.0.")] // further than the slider goes
    [InlineData("recallPackDeviations", "many", "\"many\" is not a number, so the pack deviations cannot be saved.")] // not a number
    public void A_rank_setting_saves_only_a_value_in_range(string heuristicId, string typed, string? expected)
    {
        var setting = heuristicId == RecallRankSetting.RarityBar.HeuristicId ? RecallRankSetting.RarityBar : RecallRankSetting.PackDeviations;

        Assert.Equal(expected, setting.Problem(typed, "trying it", out _));
        Assert.Contains($"\"{heuristicId}\"", setting.AppendCommand(0.5, "trying it", DateTimeOffset.UnixEpoch));
    }

    // With nothing saved both speakers count the same, so typing 1 changes nothing, and a saved weight is appended as Enrich's Threshold.
    [Fact]
    public void TheEveWeightIsUnchangedAtTheDefaultAndAppendsAsAThreshold()
    {
        Assert.True(RecallEveWeight.IsUnchanged("1", live: null));
        Assert.False(RecallEveWeight.IsUnchanged("0.5", live: null));
        Assert.Contains("\"recallEveWeight\"", RecallEveWeight.AppendCommand(0.5, "user first", DateTimeOffset.UnixEpoch));
        Assert.Contains("real(0.5)", RecallEveWeight.AppendCommand(0.5, "user first", DateTimeOffset.UnixEpoch));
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

    // set_enrich_settings writes a row only for a setting that differs from the live one, and refuses the whole change when one is out of bounds.
    [Fact]
    public void SetEnrichSettingsWritesOnlyWhatChangedAndRefusesOutOfBounds()
    {
        IReadOnlyList<IReadOnlyList<KustoRow>> none = [[], [], [], [], [], []];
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
