using System;
using System.Linq;

namespace eve.Tests;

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
            "https://evefunctionapp.azurewebsites.net/api/functions/fnGenerate/invoke",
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
