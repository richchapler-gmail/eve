using System.ComponentModel;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// The Operational tools' HTTP entry points, get_transcripts' to get_graph_selection's, on the routes Eve MCP's tools call; an admin's alone, as the
// desktop's Operational pages are.
public sealed class OperationalFunctions
{
    private readonly OperationalTools _operational;
    private readonly NodeTools _nodes;
    private readonly FunctionSettings _settings;
    private readonly ILogger<OperationalFunctions> _log;

    public OperationalFunctions(OperationalTools operational, NodeTools nodes, FunctionSettings settings, ILogger<OperationalFunctions> log)
    {
        _operational = operational;
        _nodes = nodes;
        _settings = settings;
        _log = log;
    }

    [Function(OperationalAnswer.GetTranscriptsFunctionName)]
    public Task<IActionResult> GetTranscriptsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + OperationalAnswer.GetTranscriptsFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, OperationalAnswer.GetTranscriptsFunctionName, _operational.GetTranscriptsAsync, context.CancellationToken, adminOnly: true);

    [Function(OperationalAnswer.GetChunksFunctionName)]
    public Task<IActionResult> GetChunksAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + OperationalAnswer.GetChunksFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, OperationalAnswer.GetChunksFunctionName, _operational.GetChunksAsync, context.CancellationToken, adminOnly: true);

    [Function(OperationalAnswer.GetCacheFunctionName)]
    public Task<IActionResult> GetCacheAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + OperationalAnswer.GetCacheFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, OperationalAnswer.GetCacheFunctionName, _operational.GetCacheAsync, context.CancellationToken, adminOnly: true);

    [Function(OperationalAnswer.GetGraphFunctionName)]
    public Task<IActionResult> GetGraphAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + OperationalAnswer.GetGraphFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, OperationalAnswer.GetGraphFunctionName, _operational.GetGraphAsync, context.CancellationToken, adminOnly: true);

    [Function(TranscriptTurnView.FunctionName)]
    public Task<IActionResult> GetTranscriptTurnAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + TranscriptTurnView.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, TranscriptTurnView.FunctionName, _operational.GetTranscriptTurnAsync, context.CancellationToken, adminOnly: true);

    [Function(TurnAverages.FunctionName)]
    public Task<IActionResult> GetTurnAveragesAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + TurnAverages.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, TurnAverages.FunctionName, _operational.GetTurnAveragesAsync, context.CancellationToken, adminOnly: true);

    [Function(GraphDrawing.GetDrawingFunctionName)]
    public Task<IActionResult> GetGraphDrawingAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + GraphDrawing.GetDrawingFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, GraphDrawing.GetDrawingFunctionName, _operational.GetGraphDrawingAsync, context.CancellationToken, adminOnly: true);

    [Function(GraphDrawing.GetSelectionFunctionName)]
    public Task<IActionResult> GetGraphSelectionAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + GraphDrawing.GetSelectionFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, GraphDrawing.GetSelectionFunctionName, _operational.GetGraphSelectionAsync, context.CancellationToken, adminOnly: true);

    [Function(NightlyRuns.FunctionName)]
    public Task<IActionResult> GetNightlyAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + NightlyRuns.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, NightlyRuns.FunctionName, _operational.GetNightlyAsync, context.CancellationToken, adminOnly: true);

    [Function(ChunkRechunking.FunctionName)]
    public Task<IActionResult> RechunkChunksAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + ChunkRechunking.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, ChunkRechunking.FunctionName, _operational.RechunkChunksAsync, context.CancellationToken, adminOnly: true);

    [Function(ChunkDistilling.FunctionName)]
    public Task<IActionResult> DistillChunksAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + ChunkDistilling.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, ChunkDistilling.FunctionName, _operational.DistillChunksAsync, context.CancellationToken, adminOnly: true);

    [Function(NodeJudging.FunctionName)]
    public Task<IActionResult> JudgeNodesAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + NodeJudging.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, NodeJudging.FunctionName, _operational.JudgeNodesAsync, context.CancellationToken, adminOnly: true);

    [Function(NodeMaking.SilverFunctionName)]
    public Task<IActionResult> MakeSilverNodesAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + NodeMaking.SilverFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, NodeMaking.SilverFunctionName, _nodes.MakeSilverNodesAsync, context.CancellationToken, adminOnly: true);

    [Function(NodeMaking.GoldFunctionName)]
    public Task<IActionResult> MakeGoldNodesAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + NodeMaking.GoldFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, NodeMaking.GoldFunctionName, _nodes.MakeGoldNodesAsync, context.CancellationToken, adminOnly: true);

    [Function(NodeBackfill.ToolName)]
    public Task<IActionResult> BackfillNodesAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + NodeBackfill.ToolName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, NodeBackfill.ToolName, _nodes.BackfillNodesAsync, context.CancellationToken, adminOnly: true);

    [Function(NodeMaking.LineageFunctionName)]
    public Task<IActionResult> GetNodeLineageAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + NodeMaking.LineageFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, NodeMaking.LineageFunctionName, _nodes.GetNodeLineageAsync, context.CancellationToken, adminOnly: true);

    [Function(MemoryThumbs.SetFunctionName)]
    public Task<IActionResult> SetMemoryThumbAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + MemoryThumbs.SetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, MemoryThumbs.SetFunctionName, _operational.SetMemoryThumbAsync, context.CancellationToken, adminOnly: true);

    [Function(MemoryThumbs.ListFunctionName)]
    public Task<IActionResult> ListMemoryThumbsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + MemoryThumbs.ListFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, MemoryThumbs.ListFunctionName, _operational.ListMemoryThumbsAsync, context.CancellationToken, adminOnly: true);

    [Function(KeptJokes.MarkFunctionName)]
    public Task<IActionResult> MarkJokesAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + KeptJokes.MarkFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, KeptJokes.MarkFunctionName, _operational.MarkJokesAsync, context.CancellationToken, adminOnly: true);

    // refine_chunks, Private, run by Data Factory's medallion pipeline, as the factory's identity; follow_bronze makes Silver while it is paused.
    [Function(ChunkRefining.FunctionName)]
    [Description("Private, run by Data Factory each quarter hour unless the owner has paused it: makes Silver of what was said since the last run, and Gold from Silver unless it is paused.")]
    public Task<IActionResult> RefineChunksAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + ChunkRefining.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, ChunkRefining.FunctionName, _operational.RefineChunksAsync, context.CancellationToken, adminOnly: true);

    [Function(ChunkingComparison.FunctionName)]
    public Task<IActionResult> CompareChunkingModelsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + ChunkingComparison.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, ChunkingComparison.FunctionName, _operational.CompareChunkingModelsAsync, context.CancellationToken, adminOnly: true);
}
