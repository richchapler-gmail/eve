using System;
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
        var views = ViewsAsync(cancellationToken);
        var answers = await Task.WhenAll(
            _command(DataSize.TablesCommand, cancellationToken),
            _command(DataSize.WritesLastDayCommand, cancellationToken),
            _command(DataSize.WritesByDayCommand, cancellationToken)).ConfigureAwait(false);
        var (viewsText, refusal) = await views.ConfigureAwait(false);
        return DataSize.Answer(KustoTable.Read(answers[0]), viewsText is null ? [] : KustoTable.Read(viewsText), KustoTable.Read(answers[1]), KustoTable.Read(answers[2]), refusal);
    }

    // The views are a small part of what is kept, so their refusal is told beside the tables rather than losing them.
    private async Task<(string? Text, string? Refusal)> ViewsAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await _command(DataSize.ViewsCommand, cancellationToken).ConfigureAwait(false), null);
        }
        catch (InvalidOperationException exception)
        {
            return (null, exception.Message);
        }
    }
}
