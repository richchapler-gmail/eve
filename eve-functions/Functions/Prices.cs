using System;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Functions;

// MCP tool: get_prices, every model's price per million tokens and each price it has had; and MCP tool: set_prices, a new price for one model
// in force from now, appended to Rates as Model Rates appends, so a call is priced at the rate in force when it ran.
public sealed class Prices
{
    private readonly Func<DataExplorerCostStore?> _store;
    private readonly Func<string, CancellationToken, Task<string>> _command;
    private readonly Func<DateTimeOffset> _now;

    public Prices(Func<DataExplorerCostStore?> store, Func<string, CancellationToken, Task<string>> command, Func<DateTimeOffset>? now = null)
    {
        _store = store;
        _command = command;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
        => PriceAnswer.Answer(await Store().QueryRatesAsync(cancellationToken).ConfigureAwait(false));

    public async Task<JsonNode?> SetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var rates = await Store().QueryRatesAsync(cancellationToken).ConfigureAwait(false);
        var (rate, refusal) = PriceAnswer.NewPrice(body, rates, _now());
        if (rate is null)
            return new JsonObject { ["saved"] = false, ["message"] = refusal };
        await _command(PriceAnswer.AppendCommand(EveTables.Rates, [rate]), cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["saved"] = true, ["message"] = $"Saved: {rate.Describe()}" };
    }

    private DataExplorerCostStore Store()
        => _store() ?? throw new InvalidOperationException("Data Explorer is not configured for the function app, so no price can be read.");
}
