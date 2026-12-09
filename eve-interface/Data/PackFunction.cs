using System.Globalization;

namespace maas.Data;

// What recall ranks with: the settings' lets, the names its rows carry, and fnPack's name, kept only so Deploy can drop the KQL function
// RankTurns replaced. eve-documentation/DECISIONS.md#decision-enrich-calls-fnpack
public static class PackFunction
{
    public const string Name = "fnPack";

    // How many of the closest come back beyond the packed ones, so a test can see the turn that just missed.
    public const int MeaningShown = 50;

    // A setting passed below zero is the value saved on Enrich Settings, read from Heuristics, as a run that names none recalls with.
    public const double ConfigureValue = -1;

    // The rows that carry each of the prompt's nouns and its vector, ahead of the turns, so a page can show what embed_text embedded.
    public const string NounOutcome = "noun";

    private static string LiveValue(string heuristicId)
        => $"toreal(toscalar(Heuristics | where Id == {KustoText.Quote(heuristicId)} | summarize arg_max(Timestamp, Threshold, Retired) | where Retired == false | project Threshold))";

    private static string Number(double value) => value.ToString("0.0###", CultureInfo.InvariantCulture);

    // The bar, the cap, Eve's weight, the count of turns before, the rarity bar and the pack deviations, each the call's own or Enrich Settings' when below zero, as enrich_prompt reads
    // them before ranking.
    public static string SettingsKql => string.Join("\n",
        $"let SimilarityBar = iff(similarity >= 0.0, similarity, coalesce({LiveValue(RecallSimilarity.HeuristicId)}, {Number(RecallSimilarity.Default)}));",
        $"let PackedTurnCap = max_of(1, iff(packedTurns > 0, packedTurns, toint(round(coalesce({LiveValue(RecallPackedTurns.HeuristicId)}, {Number(RecallPackedTurns.Default)})))));",
        $"let EveWeighting = iff(eveWeight >= 0.0, eveWeight, coalesce({LiveValue(RecallEveWeight.HeuristicId)}, {Number(RecallEveWeight.Default)}));",
        $"let TurnsBefore = iff(turnsBefore >= 0, turnsBefore, {RecallPrecedingTurns.LiveValueKql});",
        $"let RarityBar = iff(rarityBar >= 0.0, rarityBar, coalesce({LiveValue(RecallRankSetting.RarityBar.HeuristicId)}, {Number(RecallRankSetting.RarityBar.Default)}));",
        $"let PackDeviations = iff(packDeviations >= 0.0, packDeviations, coalesce({LiveValue(RecallRankSetting.PackDeviations.HeuristicId)}, {Number(RecallRankSetting.PackDeviations.Default)}));");

    // The pair a place inside the prompt's place is found by, "Location>Within".
    public const string WithinMatch = "Within";
}
