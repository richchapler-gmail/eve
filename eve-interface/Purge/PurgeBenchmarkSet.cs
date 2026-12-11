using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

using maas.Deploy;
using maas.Import;

namespace maas.Purge;

// One benchmark set taken back out as its import put it in, the sessions no other set's question names going with it; contests and question
// sets are left alone, since a contest is a person's judgment and a question set says what it drew.
public static class PurgeBenchmarkSet
{
    public static async Task<string> RunAsync(DataExplorerClient kusto, LongMemEvalFlavor flavor, string folder, IDeployStepLog log, CancellationToken cancellationToken)
    {
        await IngestInBulk.RunAsync(kusto, $"removing {flavor.Name}'s questions from {EveTables.Questions}", LongMemEvalPublication.RemoveQuestionsCommand(flavor), log, cancellationToken);
        long unreferenced = DataExplorerTables.ReadCount(await kusto.QueryAsync(LongMemEvalPublication.UnreferencedTurnsQuery, cancellationToken));
        if (unreferenced > 0)
            await IngestInBulk.RunAsync(kusto, $"removing {unreferenced:N0} turns no question names any more", LongMemEvalPublication.RemoveUnreferencedTurnsCommand, log, cancellationToken);

        // The set's staged turns go with it, the one purge that touches the master copy, since they were made from its questions.
        await IngestInBulk.RunAsync(kusto, $"removing {flavor.Name}'s staged turns from {EveTables.StagedBenchmarkTurns}", StagedBenchmarkTurns.RemoveCommand(flavor.Id), log, cancellationToken);

        var removed = new List<string>();
        foreach (string path in LongMemEvalLocalFiles.SetFiles(folder, flavor))
        {
            if (!File.Exists(path))
                continue;
            File.Delete(path);
            removed.Add(Path.GetFileName(path));
        }
        string summary = $"{flavor.Name} purged: its questions, its staged turns, {unreferenced:N0} turns no other set names, and {(removed.Count == 0 ? "no files" : string.Join(", ", removed))} from the folder.";
        log.Success(summary);
        return summary;
    }
}
