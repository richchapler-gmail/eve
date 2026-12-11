using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// read_journal's and write_journal_entry's HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as the journal is eve's.
public sealed class JournalFunctions
{
    private readonly Journal _journal;
    private readonly FunctionSettings _settings;
    private readonly ILogger<JournalFunctions> _log;

    public JournalFunctions(Journal journal, FunctionSettings settings, ILogger<JournalFunctions> log)
    {
        _journal = journal;
        _settings = settings;
        _log = log;
    }

    [Function(JournalTable.ReadFunctionName)]
    public Task<IActionResult> GetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + JournalTable.ReadFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, JournalTable.ReadFunctionName, _journal.ReadAsync, context.CancellationToken, adminOnly: true);

    [Function(JournalTable.WriteFunctionName)]
    public Task<IActionResult> SetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + JournalTable.WriteFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, JournalTable.WriteFunctionName, _journal.WriteAsync, context.CancellationToken, adminOnly: true);
}
