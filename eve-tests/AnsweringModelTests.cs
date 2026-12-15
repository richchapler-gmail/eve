using maas.Data;
using maas.Providers;
using maas.Deploy;
using System;
using System.Linq;

namespace maas.Tests;

// The model seats: one choice per catalog family, the default family first, a family resolving to its newest model,
// a remembered exact id read as its family, and a remembered id no family covers named rather than moved.
public sealed class AnsweringModelTests
{
    private static IReadOnlyList<AnsweringModel> Choices() => ModelChoices.From(DeployManifest.Catalog());

    // A catalog with two Sonnets, listed oldest first as the manifest lists a family, so "newest" has something to choose between.
    private static ModelCatalog TwoSonnets(string defaultFamily = "Sonnet")
        => new(
            [
                Model("claude-sonnet-5", "Sonnet"),
                Model("claude-opus-5-5", "Opus"),
                Model("claude-sonnet-5-5", "Sonnet"),
                Model("claude-haiku-5-5", "Haiku"),
            ],
            defaultFamily);

    private static CatalogModel Model(string id, string family)
        => new(id, id, "Anthropic", family, "a test model", new ModelRatePrices(2.0m, 2.5m, 0.2m, 10m),
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), "https://platform.claude.com/docs/en/about-claude/pricing",
            new DateOnly(2026, 10, 18), "a test model's list price", []);

    // Every seat offers exactly the catalog's families, so a model cannot be chosen unless Model Rates prices it.
    [Fact]
    public void TheSeatChoicesAreOnePerFamilyWithTheDefaultFirst()
    {
        var catalog = DeployManifest.Catalog();
        var choices = Choices();

        Assert.Equal(catalog.DefaultFamily, choices[0].StoredValue);
        Assert.Equal(catalog.Families.OrderBy(family => family, StringComparer.Ordinal), choices.Select(choice => choice.StoredValue).OrderBy(family => family, StringComparer.Ordinal));
        Assert.All(choices, choice =>
        {
            Assert.Equal(choice.StoredValue + " (latest)", choice.DisplayName);
            Assert.Equal(catalog.Newest(choice.StoredValue).Model, choice.ModelId);
            Assert.Equal(choice.ModelId, choice.Note);
        });
    }

    // What a seat sends is the exact id its family resolves to at that moment.
    [Theory]
    [InlineData("Sonnet", "claude-sonnet-5-5")] // a family resolves to its newest, the last of it listed
    [InlineData("sonnet", "claude-sonnet-5-5")] // a family stored in another case is still the family
    [InlineData("Opus", "claude-opus-5-5")] // a family with one model resolves to it
    [InlineData("claude-sonnet-5", "claude-sonnet-5-5")] // a remembered exact id from before families resolves to its family's newest
    [InlineData("", "claude-sonnet-5-5")] // nothing stored runs the default family's newest
    [InlineData(null, "claude-sonnet-5-5")] // no seat at all, the same
    [InlineData(" gpt-42 ", "gpt-42")] // an id no family covers is sent as stored, outside the catalog
    public void AFamilyResolvesToItsNewestModel(string? seat, string sent)
        => Assert.Equal(sent, TwoSonnets().ModelFor(seat));

    // A seat stored as an exact id, as every seat was before seats named families, reads as the family whose ids share its prefix.
    [Theory]
    [InlineData("claude-sonnet-5", "Sonnet")] // the old baseline id, no longer in the catalog
    [InlineData("CLAUDE-HAIKU-4-5", "Haiku")] // a retired Haiku, stored in another case
    [InlineData("claude-opus-5-5", "Opus")] // a current catalog id
    [InlineData("Haiku", "Haiku")] // a family name is its own family
    [InlineData("gpt-42", null)] // an id no family's prefix covers
    [InlineData("claude-3-5-sonnet-20241022", null)] // an older naming the catalog's prefixes do not cover
    [InlineData("   ", null)] // a blank seat names nothing
    [InlineData(null, null)] // no seat at all
    public void ARememberedExactIdMapsToItsFamily(string? stored, string? family)
        => Assert.Equal(family, TwoSonnets().FamilyOf(stored));

    // The default family is whatever the catalog marks, not a model compiled in.
    [Theory]
    [InlineData("Sonnet", "claude-sonnet-5-5")] // the family the manifest marks today
    [InlineData("Opus", "claude-opus-5-5")] // another family marked default moves every unset seat with it
    [InlineData("haiku", "claude-haiku-5-5")] // the mark is read whatever its case
    public void TheDefaultFamilyComesFromTheCatalog(string defaultFamily, string baseline)
    {
        var catalog = TwoSonnets(defaultFamily);

        Assert.Equal(baseline, catalog.DefaultModel);
        Assert.Equal(baseline, ModelSelectionStore.ModelForTurn(catalog, null));
    }

    // A default with no model would leave every unset seat running on nothing.
    [Fact]
    public void ADefaultFamilyTheCatalogDoesNotHoldIsRefused()
        => Assert.Throws<InvalidOperationException>(() => TwoSonnets("Mistral"));

    // The manifest moves restating to Haiku and keeps chunking on Sonnet, each resolved to its family's newest, so Deploy All writes those two ids.
    [Fact]
    public void TheManifestRestatesOnHaikuAndSummarizesOnSonnet()
    {
        var catalog = DeployManifest.Catalog();
        Assert.Equal((catalog.Newest("Haiku").Model, catalog.Newest("Sonnet").Model), (catalog.RestateModel, catalog.SummarizeModel));
    }

    // A summary job's family is read like a seat's: unnamed runs the default family, any case is the family, and one the catalog lacks stops the deploy.
    [Theory]
    [InlineData(null, "claude-sonnet-5-5")] // unnamed runs the default family's newest
    [InlineData("haiku", "claude-haiku-5-5")] // a family in another case
    [InlineData("Sonnet", "claude-sonnet-5-5")] // a family with two models resolves to its newest
    [InlineData("Mistral", null)] // a family the catalog lacks is refused
    public void ASummaryJobsFamilyResolvesLikeASeat(string? family, string? model)
    {
        if (model is null)
            Assert.Throws<InvalidOperationException>(() => new ModelCatalog(TwoSonnets().Models, "Sonnet", restateFamily: family));
        else
            Assert.Equal(model, new ModelCatalog(TwoSonnets().Models, "Sonnet", restateFamily: family).RestateModel);
    }

    // Whether a model call ran on the baseline is a fact the desktop and the TurnConfigurations row must agree
    // on, so both read the same two words from here.
    [Theory]
    [InlineData("claude-sonnet-5-5", "baseline")] // the baseline's own id
    [InlineData("CLAUDE-SONNET-5-5", "baseline")] // the baseline's id in another case
    [InlineData("", "baseline")] // nothing sent runs the baseline
    [InlineData(null, "baseline")] // no model at all, the same
    [InlineData("claude-opus-5-5", "override")] // another family
    [InlineData("claude-sonnet-5", "override")] // an older Sonnet is not the baseline, which is an exact id
    public void TheBaselineAndAnOverrideAreNamedInTheSameTwoWordsTheRowUses(string? modelId, string source)
        => Assert.Equal(source, AnsweringModels.SourceOf(modelId, "claude-sonnet-5-5"));

    // A remembered seat no family covers is reported by id so the tab can show it as such; a family or an id of one is not.
    [Theory]
    [InlineData("gpt-42", "gpt-42")] // an unknown id stays outside the catalog
    [InlineData(" gpt-42 ", "gpt-42")] // the same, as stored with stray space
    [InlineData("claude-sonnet-5", null)] // removed from the catalog, but Sonnet covers it, so the seat moves to Sonnet (latest)
    [InlineData("CLAUDE-OPUS-5-5", null)] // a catalog id in another case
    [InlineData("Haiku", null)] // a family
    [InlineData(null, null)] // nothing remembered, so the seat starts on the default family
    public void AnUnknownIdIsOutsideTheCatalog(string? stored, string? reported)
        => Assert.Equal(reported, ModelChoices.StoredOutsideCatalog(DeployManifest.Catalog(), stored));

}

// ONE BASELINE, A MODEL PER ACTIVE CALL, AND THE CONFIGURATION ON RECORD.
// AnsweringModelTests pins the baseline and diagram contract; this pins the Submit and Judge keys,
// what travels with a turn, and how a seat's choice is persisted.
public sealed class PerStageModelTests
{
    // ONE SETTINGS KEY PER CALL. A shared key would restore one call's model into every call's dropdown.
    [Fact]
    public void EachCallsChoiceIsRememberedUnderItsOwnKey()
    {
        var keys = ModelCalls.All.Select(ModelSelectionStore.CallModelKey).ToArray();

        Assert.Equal(2, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(["selectedModelId:submit", "selectedModelId:judge"], keys);
    }

    // A family chosen on Configure sends that family's newest model, so a new release is picked up without choosing again.
    [Theory]
    [InlineData("  Opus  ", "claude-opus-5-5")] // a family, as the seat now stores it
    public void ACallWithAChoiceSendsItsFamilysNewestModel(string chosen, string sent)
        => Assert.Equal(sent, ModelSelectionStore.ModelForTurn(maas.Deploy.DeployManifest.Catalog(), chosen));

    // Choosing the judge's model changes only the judge, so one call's choice never leaks into another's.
    [Fact]
    public void ACallsChoiceIsWrittenAndReadBackUnderThatCallAlone()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var store = new ModelSelectionStore(
            key => values.TryGetValue(key, out string? value) ? value : null,
            (key, value) => values[key] = value);

        store.SaveCallModel(ModelCalls.Judge, "Opus");

        Assert.Equal("Opus", store.ReadCallModel(ModelCalls.Judge));

        foreach (string other in ModelCalls.All.Where(call => call != ModelCalls.Judge))
            Assert.Null(store.ReadCallModel(other));
    }
}

// The [AI Model] section prints one deployed answering route and the desktop's model.
public sealed class AiRouteTests
{
    private static string ValueOf(System.Collections.Generic.IReadOnlyList<AiRouteLine> lines, string label)
        => lines.Single(line => line.Label == label).Value ?? "NULL";

    private static string SourceOf(System.Collections.Generic.IReadOnlyList<AiRouteLine> lines, string label)
        => lines.Single(line => line.Label == label).Source;

    // The baseline as the catalog's default family resolves today.
    private const string Baseline = "claude-sonnet-5-5";

    private static System.Collections.Generic.IReadOnlyList<AiRouteLine> Describe(string? desktopModel)
        => AiRoutes.Describe(
            "evefunction_process",
            "https://evefunc.azurewebsites.net/api/functions/fnGenerate/invoke",
            "deployed function",
            desktopModel,
            desktopModel == null ? "no model chosen" : $"Submit dropdown, {AnsweringModels.SourceOf(desktopModel, Baseline)}");

    // The source column says a dropdown away from the baseline is an override, so the row cannot read as the system's baseline.
    [Fact]
    public void ASubmitDropdownAwayFromTheBaselineShowsAsAnOverride()
    {
        var lines = Describe("claude-haiku-5-5");

        Assert.Equal("claude-haiku-5-5", ValueOf(lines, "Desktop model"));
        Assert.Contains("override", SourceOf(lines, "Desktop model"), StringComparison.OrdinalIgnoreCase);
    }

    // The ordinary case: the dropdown on the baseline says so, rather than leaving the reader to compare ids.
    [Fact]
    public void TheSubmitDropdownOnTheBaselineSaysBaseline()
    {
        var lines = Describe(Baseline);

        Assert.Equal(Baseline, ValueOf(lines, "Desktop model"));
        Assert.Equal("Submit dropdown, baseline", SourceOf(lines, "Desktop model"));
    }

    // NO ROUTE IS A STATEMENT, NOT A MISSING VALUE. "NULL" would say the lookup failed.
    [Fact]
    public void AnUndeployedFunctionSaysSoRatherThanReadingAsAMissingValue()
    {
        var lines = AiRoutes.Describe(
            null, null, "deploy this step",
            null, "no model chosen");

        Assert.Equal(AiRoutes.NoSeat, ValueOf(lines, "Answers"));
        Assert.Equal(AiRoutes.NoSeat, ValueOf(lines, "Endpoint"));
        Assert.Equal("deploy this step", SourceOf(lines, "Answers"));
    }

    // An unused picker is different from an undeployed function: the route is deployed even when no model is chosen.
    [Fact]
    public void AnUnusedPickerIsDistinguishableFromAnUndeployedFunction()
    {
        var lines = Describe(null);

        Assert.Equal(AiRoutes.NoModel, ValueOf(lines, "Desktop model"));
        Assert.NotEqual(AiRoutes.NoSeat, ValueOf(lines, "Desktop model"));
        Assert.Equal("evefunction_process", ValueOf(lines, "Answers"));
        Assert.Equal("no model chosen", SourceOf(lines, "Desktop model"));
    }
}
