using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// One AzureCosts row: one capture of one UTC day's cost for one resource and meter. The pipeline appends and re-reads a trailing window, so each day reads as the whole of its latest capture.
public sealed record AzureCostRow(
    DateTimeOffset CapturedAt,
    DateOnly UsageDate,
    string ResourceId,
    string MeterSubCategory,
    decimal Cost,
    string Currency);

// One AnthropicCosts row: one capture of one UTC day's actual dollars for one cost report description. Each day reads as its latest capture, as for Azure.
public sealed record AnthropicCostRow(
    DateTimeOffset CapturedAt,
    DateOnly UsageDate,
    string Description,
    string Model,
    string CostType,
    decimal Cost,
    string Currency);

// One transcribed turn as the Costs tab counts it: its first Exchange timestamp and the channel that carried it.
public sealed record CostTurn(string TurnId, DateTimeOffset Timestamp, string Channel);

// A manifest resource, the ARM id the deploy gives it, and which channel's turns carry its Azure cost.
public sealed record CostManifestResource(string Id, string Name, string ArmId, CostTieOff TieOff = CostTieOff.Shared);

// Which turns a resource's Azure cost is charged to, declared per resource in the deploy manifest as costTieOff.
// eve-documentation/DECISIONS.md#decision-the-manifest-declares-which-channel-a-resources-cost-belongs-to
public enum CostTieOff
{
    // Every turn. A resource the manifest does not declare has no tie-off and is in no turn's cost.
    Shared,

    // Desktop turns only.
    Desktop
}

public static class CostTieOffs
{
    public const string Shared = "shared";
    public const string Desktop = "desktop";

    // Null for anything else, so a misspelt declaration is caught rather than read as shared.
    public static CostTieOff? Parse(string? declared)
        => (declared ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            Shared => CostTieOff.Shared,
            Desktop => CostTieOff.Desktop,
            _ => null
        };

    public static string Text(CostTieOff tieOff) => tieOff switch
    {
        CostTieOff.Desktop => Desktop,
        _ => Shared
    };

}
