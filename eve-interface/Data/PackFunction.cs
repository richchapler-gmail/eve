using System.Globalization;

namespace maas.Data;

// What recall chooses with: the settings' lets, and fnPack's name, kept only so Deploy can drop the KQL function enrich_prompt replaced. decision-enrich-calls-fnpack
public static class PackFunction
{
    public const string Name = "fnPack";

    private static string Number(double value) => value.ToString("0.0###", CultureInfo.InvariantCulture);

    // The bar, the cap, Eve's weight, the rarity bar and the pack deviations, each the call's own or Packing's when below zero, as enrich_prompt reads
    // them before choosing.
    public static string SettingsKql => string.Join("\n",
        $"let SimilarityBar = iff(similarity >= 0.0, similarity, coalesce({RecallSetting.LiveThresholdKql(RecallSimilarity.HeuristicId)}, {Number(RecallSimilarity.Default)}));",
        $"let PackedTurnCap = max_of(1, iff(packedTurns > 0, packedTurns, toint(round(coalesce({RecallSetting.LiveThresholdKql(RecallPackedTurns.HeuristicId)}, {Number(RecallPackedTurns.Default)})))));",
        $"let EveWeighting = iff(eveWeight >= 0.0, eveWeight, coalesce({RecallSetting.LiveThresholdKql(RecallEveWeight.HeuristicId)}, {Number(RecallEveWeight.Default)}));",
        $"let RarityBar = iff(rarityBar >= 0.0, rarityBar, coalesce({RecallSetting.LiveThresholdKql(RecallRankSetting.RarityBar.HeuristicId)}, {Number(RecallRankSetting.RarityBar.Default)}));",
        $"let PackDeviations = iff(packDeviations >= 0.0, packDeviations, coalesce({RecallSetting.LiveThresholdKql(RecallRankSetting.PackDeviations.HeuristicId)}, {Number(RecallRankSetting.PackDeviations.Default)}));");
}
