using System;

namespace maas.Data;

// One recall setting kept as a Heuristics row read through its Threshold column: the query for its live version and the row that saves a new one,
// shared by recallSimilarity, recallPackedTurns and recallEveWeight so each saves and reads the same way.
public static class RecallSetting
{
    public static string LiveQuery(string heuristicId)
        => $"{EveTables.Heuristics} | where Id == {KustoText.Quote(heuristicId)} " +
           "| summarize arg_max(Timestamp, Threshold, Reason, Source, Retired) by Id | where Retired == false " +
           "| project Timestamp, Threshold, Reason, Source";

    // The live Threshold alone as a KQL scalar, null when no version is saved, so a query that ranks by the setting reads it the same way the pane shows it.
    public static string LiveThresholdKql(string heuristicId)
        => $"toreal(toscalar({EveTables.Heuristics} | where Id == {KustoText.Quote(heuristicId)} | summarize arg_max(Timestamp, Threshold, Retired) | where Retired == false | project Threshold))";

    // One version row, appended; Stage and Purpose say Enrich packs with it. The value is written as the caller spells it.
    public static string AppendCommand(string heuristicId, string text, string value, string reason, DateTimeOffset at)
    {
        string moment = $"datetime({at.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffffffZ})";

        return $@".set-or-append {EveTables.Heuristics} <|
datatable(Id: string, Text: string, Timestamp: datetime, Source: string, Reason: string, Retired: bool, Stage: string, Purpose: string, Words: dynamic, Threshold: real)
[
	{KustoText.Quote(heuristicId)}, {KustoText.Quote(text)}, {moment}, {KustoText.Quote(HeuristicEdit.ByOwner)}, {KustoText.Quote(reason.Trim())}, false, {KustoText.Quote(HeuristicStages.Enrich)}, {KustoText.Quote(AnalyzePurpose.PromptPacking)}, dynamic(null), real({value})
]";
    }
}
