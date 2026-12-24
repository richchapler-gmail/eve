using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tool: get_data_size, how much each Data Explorer table holds and how much was written to it, read from the cluster's own statistics,
// so asking scans no rows.
public sealed class GetDataSize
{
    private readonly Func<string, CancellationToken, Task<string>> _command;

    public GetDataSize(Func<string, CancellationToken, Task<string>> command) => _command = command;

    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var views = ToleratedAsync(DataSize.ViewsCommand, cancellationToken);
        var policies = ToleratedAsync(DataSize.UpdatePoliciesCommand, cancellationToken);
        var sources = ToleratedAsync(DataSize.ViewSourcesCommand, cancellationToken);
        var answers = await Task.WhenAll(
            _command(DataSize.TablesCommand, cancellationToken),
            _command(DataSize.WritesLastDayCommand, cancellationToken),
            _command(DataSize.WritesByDayCommand, cancellationToken)).ConfigureAwait(false);
        var (viewRows, viewsRefusal) = await views.ConfigureAwait(false);
        var (policyRows, policiesRefusal) = await policies.ConfigureAwait(false);
        var (sourceRows, sourcesRefusal) = await sources.ConfigureAwait(false);
        return DataSize.Answer(KustoTable.Read(answers[0]), viewRows, KustoTable.Read(answers[1]), KustoTable.Read(answers[2]), viewsRefusal,
            DataSize.FilledBy(policyRows, sourceRows), policiesRefusal ?? sourcesRefusal);
    }

    // The views and what fills each table are a small part of the answer, so a refusal of one is told beside the tables rather than losing them.
    private async Task<(IReadOnlyList<KustoRow> Rows, string? Refusal)> ToleratedAsync(string command, CancellationToken cancellationToken)
    {
        try
        {
            return (KustoTable.Read(await _command(command, cancellationToken).ConfigureAwait(false)), null);
        }
        catch (InvalidOperationException exception)
        {
            return ([], exception.Message);
        }
    }
}
