using System.ComponentModel;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// Silver made a turn at a time: follow_bronze, off the hub as the turn's Bronze is kept, and make_silver_chunks, by hand for a few named turns. Both run SilverTools' one way of making it.
// decision-silver-follows-bronze
public sealed class SilverFunctions
{
    private readonly SilverTools _silver;
    private readonly FunctionSettings _settings;
    private readonly ILogger<SilverFunctions> _log;

    public SilverFunctions(SilverTools silver, FunctionSettings settings, ILogger<SilverFunctions> log)
    {
        _silver = silver;
        _settings = settings;
        _log = log;
    }

    // On a consumer group of its own, so a turn's Silver never holds up the next turn. embed_turn hands a turn on only while Silver Follows Bronze is on.
    [Function(SilverMaking.FollowFunctionName)]
    [Description("Private, run off the hub: makes a turn's Silver as soon as its Bronze is kept.")]
    public Task FollowBronzeAsync(
        [EventHubTrigger("%" + SendEvent.RecordsHubSetting + "%", Connection = SendEvent.EmbedTurnConnection, ConsumerGroup = SendEvent.FollowBronzeConsumerGroup, IsBatched = true)] string[] records,
        FunctionContext context)
        => _silver.FollowAsync(records, line => AnswerInvoke.FailureLog?.Info(line, LogTypes.Function), line => AnswerInvoke.FailureLog?.Error(line, LogTypes.Function), context.CancellationToken);

    [Function(SilverMaking.ToolName)]
    public Task<IActionResult> MakeSilverChunksAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + SilverMaking.ToolName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, SilverMaking.ToolName, _silver.MakeByHandAsync, context.CancellationToken, adminOnly: true);
}
