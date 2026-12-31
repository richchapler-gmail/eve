using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// MCP tool: find_code, where in eve's own code something is done, read from the index and with no model: the nearest pieces to some words, or the ones
// most others call when none are given. An admin's alone.
public sealed class FindCodeFunctions
{
    private readonly SearchCode _find;
    private readonly FunctionSettings _settings;
    private readonly ILogger<FindCodeFunctions> _log;

    public FindCodeFunctions(SearchCode find, FunctionSettings settings, ILogger<FindCodeFunctions> log)
    {
        _find = find;
        _settings = settings;
        _log = log;
    }

    [Function(CodeTable.FunctionName)]
    public Task<IActionResult> InvokeAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + CodeTable.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, CodeTable.FunctionName, _find.FindAsync, context.CancellationToken, adminOnly: true);
}

// find_code's work, apart from its entry point, since the host builds an entry point itself and can hand it only a type it knows, never a bare query.
public sealed class SearchCode(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query)
{
    public async Task<JsonNode?> FindAsync(JsonObject body, CancellationToken cancellationToken)
        => await CodeTable.FindAsync(query, JsonKinds.StringOrNull(body[CodeTable.WordsField]), cancellationToken).ConfigureAwait(false);
}
