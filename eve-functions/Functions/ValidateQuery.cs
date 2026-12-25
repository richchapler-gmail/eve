using System;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tool: validate_query, whether a query keeps the rules for a fast one, by its text and by Data Explorer's plan of it; it is never run.
public sealed class ValidateQuery
{
    private readonly Func<string, CancellationToken, Task<string>> _command;

    public ValidateQuery(Func<string, CancellationToken, Task<string>> command) => _command = command;

    public async Task<JsonNode?> ValidateAsync(JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        string? query = body[QueryRules.QueryField]?.GetValueKind() == JsonValueKind.String ? body[QueryRules.QueryField]!.GetValue<string>() : null;
        if (QueryRules.Refusal(query) is { } refusal)
            return QueryRules.Answer([], null, null, refusal);

        var findings = QueryRules.Read(query!);
        try
        {
            var (read, error, rowsHeld) = QueryRules.Plan(await _command(QueryRules.PlanCommand(query!), cancellationToken).ConfigureAwait(false));
            // A take or a top whose count is a toscalar needs its value, which is never worked out here, so that refusal says nothing of the query.
            return error is not null && QueryRules.NeedsAValue(error) && QueryRules.PlanCommand(query!).Contains(QueryRules.NoRows, StringComparison.Ordinal)
                ? QueryRules.Answer(findings, null, null, $"Data Explorer needs a value this check never works out: {error}")
                : QueryRules.Answer(findings, error, rowsHeld, read ? null : "Data Explorer gave no plan.");
        }
        // The rules read from the text still stand when the cluster is stopped, busy or will not read the query.
        catch (Exception failure) when (failure is InvalidOperationException or HttpRequestException or TimeoutException or JsonException && !cancellationToken.IsCancellationRequested)
        {
            return QueryRules.Answer(findings, null, null, failure.Message);
        }
    }
}
