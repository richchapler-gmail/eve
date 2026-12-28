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
    private static ModelCatalog TwoSonnets(string defaultFamily = "Sonnet", string? small = null, string? restateSize = null, string vendor = "Anthropic")
        => new(
            [
                Model("claude-sonnet-5", "Sonnet"),
                Model("claude-opus-5-5", "Opus"),
                Model("claude-sonnet-5-5", "Sonnet"),
                Model("claude-haiku-5-5", "Haiku"),
                Model("other-1", "Other") with { Vendor = vendor },
            ],
            defaultFamily, small is null ? null : new Dictionary<string, string> { ["Small"] = small, ["Medium"] = "Sonnet", ["Large"] = "Opus" }, restateSize);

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

    // A default with no model would leave every unset seat running on nothing.
    [Fact]
    public void ADefaultFamilyTheCatalogDoesNotHoldIsRefused()
        => Assert.Throws<InvalidOperationException>(() => TwoSonnets("Mistral"));

    // Every size in the manifest has a model behind it, and both summary jobs run on the small one, so Deploy All writes that id for both.
    [Fact]
    public void TheManifestSizesEveryModelAndRestatesAndSummarizesOnASmallOne()
    {
        var catalog = DeployManifest.Catalog();
        Assert.Equal(["Small", "Medium", "Large"], ModelSizes.All.Where(size => catalog.OfSize(size) is not null));
        Assert.Equal((catalog.OfSize("Small")!.Model, catalog.OfSize("Small")!.Model), (catalog.RestateModel, catalog.SummarizeModel));
    }

    // A summary job names a size, and moving that size to another family moves the job with nothing else changed.
    [Theory]
    [InlineData("Haiku", null, "claude-haiku-5-5")] // unnamed runs on Small
    [InlineData("Opus", null, "claude-opus-5-5")] // Small moved to another family takes the job with it
    [InlineData("Haiku", "medium", "claude-sonnet-5-5")] // a size in another case, its family with two models resolving to the newest
    public void ASummaryJobRunsOnTheModelBehindItsSize(string small, string? size, string model)
        => Assert.Equal(model, TwoSonnets(small: small, restateSize: size).RestateModel);

    // A size nothing can run stops the deploy, since every job on it would fail on its next call.
    [Theory]
    [InlineData("Mistral", null, "Anthropic")] // a family the catalog lacks
    [InlineData("Other", null, "Elsewhere")] // a maker no code here can call
    [InlineData("Haiku", "Tiny", "Anthropic")] // a job given a size there is none of
    public void ASizeNothingCanRunIsRefused(string small, string? size, string vendor)
        => Assert.Throws<InvalidOperationException>(() => TwoSonnets(small: small, restateSize: size, vendor: vendor));

    // A choice is kept as a size, and one kept as a family before sizes reads as the size that family is behind.
    [Theory]
    [InlineData(" large ", "Large")] // a size in another case
    [InlineData("Haiku", "Small")] // a family, as choices were kept
    [InlineData("claude-sonnet-5", "Medium")] // a model id, as a deployed job's is
    [InlineData("Other", null)] // a family behind no size
    [InlineData(null, null)] // nothing
    public void AWordIsReadAsTheSizeItNames(string? named, string? size)
        => Assert.Equal(size, TwoSonnets(small: "Haiku").SizeOf(named));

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

}

// The Submit and Judge keys, what travels with a turn, and how a seat's choice is persisted; AnsweringModelTests pins the baseline beside it.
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
