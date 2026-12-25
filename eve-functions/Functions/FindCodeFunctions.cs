using System;
using System.Collections.Generic;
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
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly FunctionSettings _settings;
    private readonly ILogger<FindCodeFunctions> _log;

    public FindCodeFunctions(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, FunctionSettings settings, ILogger<FindCodeFunctions> log)
    {
        _query = query;
        _settings = settings;
        _log = log;
    }

    [Function(CodeTable.FunctionName)]
    public Task<IActionResult> InvokeAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + CodeTable.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, CodeTable.FunctionName, async (body, token) => await CodeTable.FindAsync(_query, JsonKinds.StringOrNull(body[CodeTable.WordsField]), token).ConfigureAwait(false), context.CancellationToken, adminOnly: true);
}
