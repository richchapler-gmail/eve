using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// read_logs' and get_logs' HTTP entry points, on the route Eve MCP's tool calls; an admin's alone, as Logs hold every person's prompts; anonymous at the host because Easy Auth validates the token and CheckCaller refuses the rest.
public sealed class ReadLogsFunctions
{
    private readonly ReadLogs _readLogs;
    private readonly FunctionSettings _settings;
    private readonly ILogger<ReadLogsFunctions> _log;

    public ReadLogsFunctions(ReadLogs readLogs, FunctionSettings settings, ILogger<ReadLogsFunctions> log)
    {
        _readLogs = readLogs;
        _settings = settings;
        _log = log;
    }

    [Function(LogQuery.ReadLogsFunctionName)]
    public Task<IActionResult> ReadLogsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + LogQuery.ReadLogsFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, LogQuery.ReadLogsFunctionName,
            (body, token) => _readLogs.ReadAsync(body, token),
            context.CancellationToken,
            adminOnly: true);

    [Function(LogsPage.FunctionName)]
    public Task<IActionResult> GetLogsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + LogsPage.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, LogsPage.FunctionName, _readLogs.GetAsync, context.CancellationToken, adminOnly: true);
}
