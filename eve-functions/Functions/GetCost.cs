using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// MCP tool: what eve has cost, each UTC day's Claude and Azure apart and together, and the month to date with its projection, as numbers a
// chat can say and a page can draw, priced by the same CostAnalysis the desktop's Costs page uses. A figure the data cannot reach is null,
// never zero. decision-a-web-interface-reads-eve-through-mcp-alone
public sealed class GetCost
{
    public const string FunctionName = CostAnswer.FunctionName;

    private readonly Func<DataExplorerCostStore?> _store;

    private readonly string? _testGroup;

    public GetCost(Func<DataExplorerCostStore?> store, string? testGroup = null) => (_store, _testGroup) = (store, testGroup);

    public async Task<JsonNode?> ReadAsync(JsonObject body, CancellationToken cancellationToken)
    {
        int days = CostAnswer.Days(body);
        var range = CostAnswer.Range(body);
        var store = _store() ?? throw new InvalidOperationException("Data Explorer is not configured for the function app, so no cost can be read.");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var floor = CostAnalysis.ReadFloor(today);
        var notes = new List<string>();

        async Task<IReadOnlyList<T>> Read<T>(string table, Func<Task<IReadOnlyList<T>>> read)
        {
            try { return await read().ConfigureAwait(false); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                notes.Add($"{table} could not be read, so its figures are unknown: {exception.Message}");
                return [];
            }
        }

        var calls = await Read(EveTables.Costs, () => store.QueryWindowAsync(floor, cancellationToken)).ConfigureAwait(false);
        var azure = await Read(EveTables.AzureCosts, () => store.QueryAzureCostsAsync(floor, cancellationToken)).ConfigureAwait(false);
        var anthropic = await Read(EveTables.AnthropicCosts, () => store.QueryAnthropicCostsAsync(floor, cancellationToken)).ConfigureAwait(false);
        var turns = await Read(EveTables.Transcripts, () => store.QueryTurnsAsync(floor, cancellationToken)).ConfigureAwait(false);
        CostRateTable rates;
        try { rates = await store.QueryRatesAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            notes.Add($"{EveTables.Rates} could not be read, so the ledger is unpriced: {exception.Message}");
            rates = new CostRateTable([]);
        }

        // The function app holds no deploy manifest, so Azure is billed whole rather than split by channel as the desktop splits it.
        var analysis = new CostAnalysis(new CostAnalysisInputs(calls, rates, azure, anthropic, turns, []));
        return CostAnswer.Answer(analysis, today, days, notes, range, CostAnswer.CallsSince(body), _testGroup);
    }
}
