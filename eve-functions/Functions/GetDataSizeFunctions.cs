using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// get_data_size's HTTP entry point, on the route Eve MCP's tool calls; an admin's alone, as cost is.
public sealed class GetDataSizeFunctions
{
    private readonly GetDataSize _size;
    private readonly FunctionSettings _settings;
    private readonly ILogger<GetDataSizeFunctions> _log;

    public GetDataSizeFunctions(GetDataSize size, FunctionSettings settings, ILogger<GetDataSizeFunctions> log)
    {
        _size = size;
        _settings = settings;
        _log = log;
    }

    [Function(DataSize.FunctionName)]
    public Task<IActionResult> GetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + DataSize.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, DataSize.FunctionName, _size.GetAsync, context.CancellationToken, adminOnly: true);
}
