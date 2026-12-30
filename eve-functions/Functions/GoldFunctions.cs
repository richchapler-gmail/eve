using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// make_gold_chunks, by hand for a few Silver memories, shown, and kept only when told to.
public sealed class GoldFunctions
{
    private readonly GoldTools _gold;
    private readonly FunctionSettings _settings;
    private readonly ILogger<GoldFunctions> _log;

    public GoldFunctions(GoldTools gold, FunctionSettings settings, ILogger<GoldFunctions> log)
    {
        _gold = gold;
        _settings = settings;
        _log = log;
    }

    [Function(GoldMaking.ToolName)]
    public Task<IActionResult> MakeGoldChunksAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + GoldMaking.ToolName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, GoldMaking.ToolName, _gold.MakeByHandAsync, context.CancellationToken, adminOnly: true);
}
