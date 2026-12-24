using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Providers;

namespace maas.Functions;

// Transcribe's HTTP entry points, on the routes the clients compose; Prepare has its own, in PrepareFunctions.
// Anonymous at the host because Easy Auth validates the token and CheckCaller refuses any caller without the invoke app role.
public sealed class TranscribeFunctions
{
    private const string RoutePrefix = "transcribe/functions/";

    private readonly TranscribeEntryPoints _entryPoints;
    private readonly FunctionSettings _settings;
    private readonly ILogger<TranscribeFunctions> _log;

    public TranscribeFunctions(TranscribeEntryPoints entryPoints, FunctionSettings settings, ILogger<TranscribeFunctions> log)
    {
        _entryPoints = entryPoints;
        _settings = settings;
        _log = log;
    }

    // send_event, called by the desktop and by Eve MCP's tool of the same name, the gateway naming channel and person: the turn put on the hub for embed_turn.
    [Function(TranscribeClient.SendFunctionName)]
    public Task<IActionResult> SendEventAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + TranscribeClient.SendFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => SendAsync(request, TranscribeClient.SendFunctionName, context);

    // embed_turn, on its own consumer group of the records hub: each turn send_event put there, embedded and sent on as its Transcripts row.
    // Its name starts with a letter, not the two underscores of a private function, because Azure Functions refuses any other.
    // decision-send-event-only-sends-and-embed-turn-embeds-off-the-hub
    [Function(EmbedTurnFunctionName)]
    [Description("Private, run by an MCP tool: embeds each turn send_event sent and records it in Transcripts.")]
    public async Task EmbedTurnAsync(
        [EventHubTrigger("%" + maas.Data.SendEvent.RecordsHubSetting + "%", Connection = maas.Data.SendEvent.EmbedTurnConnection, ConsumerGroup = maas.Data.SendEvent.EmbedTurnConsumerGroup, IsBatched = true)] string[] records,
        FunctionContext context)
    {
        var results = await _entryPoints.EmbedTurnsAsync(records, context.CancellationToken).ConfigureAwait(false);
        foreach (var failed in results.Where(result => result["ok"] is JsonValue ok && ok.TryGetValue(out bool sent) && !sent))
            _log.LogWarning("embed_turn could not record turn {TurnId}: {Failure}", failed["turnId"]?.ToString(), failed["failure"]?.ToJsonString());
    }

    public const string EmbedTurnFunctionName = "embed_turn";

    // embed_entity_vectors, which a live turn runs after its send and a trial when a question's history has landed, on a route so the Test page and
    // a backfill call the same function. decision-every-embedding-is-made-in-the-function-app
    [Function(EmbedEntityVectors.FunctionName)]
    [Description("Private: gives each noun and place a turn said its vector, once ever.")]
    public Task<IActionResult> EmbedEntityVectorsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + EmbedEntityVectors.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, EmbedEntityVectors.FunctionName,
            (body, token) => _entryPoints.EntityVectors.RunAsync(body, token),
            context.CancellationToken);

    // redo_outdated_turns, Private, run by Data Factory's nightly redo: the newest turns summarized under an older rule, summarized again.
    [Function(maas.Data.RedoTurns.FunctionName)]
    [Description("Private, run by Data Factory each night: summarizes again the newest turns summarized under an older rule.")]
    public Task<IActionResult> RedoOutdatedTurnsAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = FunctionAppRoutes.FunctionsItem + "/" + maas.Data.RedoTurns.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, maas.Data.RedoTurns.FunctionName,
            (body, token) => _entryPoints.RedoOutdatedTurnsAsync(body, token),
            context.CancellationToken);

    private Task<IActionResult> SendAsync(HttpRequest request, string name, FunctionContext context)
    {
        var (channel, user) = Asking(request);
        string? userName = user is null ? null : TranscribeTurn.ForwardedName(request.Headers[TranscribeClient.UserNameHeader].ToString());
        return AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, name,
            async (body, token) => TranscribeEntryPoints.Shown(await _entryPoints.SendEventAsync(body, channel, user, token, userName).ConfigureAwait(false),
                body["detail"] is JsonValue asked && asked.TryGetValue(out bool detail) && detail),
            context.CancellationToken,
            adminOnly: false);
    }

    // Eve-Channel and Eve-User count only from the gateway; a person sending them directly is recorded as the desktop's turn says.
    private (string? Channel, string? User) Asking(HttpRequest request)
    {
        var caller = CheckCaller.Run(request.Headers[CheckCaller.PrincipalHeader].ToString(), _settings.CallerRole);
        var asking = NameAskingUser.Run(caller, request.Headers[TranscribeClient.UserHeader].ToString(), request.Headers[TranscribeClient.ChannelHeader].ToString());
        return asking.MayNameAnyone ? (null, null) : (request.Headers[TranscribeClient.ChannelHeader].ToString(), asking.UserId);
    }

    [Function("TranscribeFingerprint")]
    [Description("Private: the shape of the record a turn is saved as.")]
    public Task<IActionResult> FingerprintAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + "transcribe_fingerprint/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, "transcribe_fingerprint",
            (_, _) => Task.FromResult(TranscribeEntryPoints.Fingerprint()),
            context.CancellationToken);

    [Function("TranscribeDiagnose")]
    [Description("Private: checks that a turn can be recorded.")]
    public Task<IActionResult> DiagnoseAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = RoutePrefix + "diagnose_transcribe/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunAsync(request, _settings, _log, "diagnose_transcribe",
            (_, token) => _entryPoints.DiagnoseAsync(token),
            context.CancellationToken);
}
