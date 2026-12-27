using System.ComponentModel;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// Eve Remote's HTTP entry points: get_hearth_status, stop_hearth, start_hearth, the memory files' three and run_hearth_job on the routes Eve MCP's tools call, an admin's alone, and the two routes Hearth's
// service reaches through the gateway's device route, which the function app admits only from the gateway's own identity.
public sealed class HearthWorkFunctions
{
    private readonly HearthWork _work;
    private readonly OwnerPress _press;
    private readonly FunctionSettings _settings;
    private readonly ILogger<HearthWorkFunctions> _log;

    public HearthWorkFunctions(HearthWork work, OwnerPress press, FunctionSettings settings, ILogger<HearthWorkFunctions> log)
    {
        _work = work;
        _press = press;
        _settings = settings;
        _log = log;
    }

    private static string? Gateway() => System.Environment.GetEnvironmentVariable(HomeBackup.GatewaySetting);

    // get_hearth_status, MCP tool: Hearth asked how it is, its answer or why none came.
    [Function(HearthWork.GetStatusFunctionName)]
    public Task<IActionResult> GetStatusAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HearthWork.GetStatusFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, HearthWork.GetStatusFunctionName, _work.GetStatusAsync, context.CancellationToken, adminOnly: true);

    // stop_hearth, MCP tool: Hearth cut off until it is started.
    [Function(HearthWork.StopFunctionName)]
    public Task<IActionResult> StopAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HearthWork.StopFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, HearthWork.StopFunctionName, _work.StopAsync, context.CancellationToken, adminOnly: true);

    // start_hearth, MCP tool: a stopped Hearth let work again, by a press on the web page; a chat only asks.
    [Function(HearthWork.StartFunctionName)]
    public Task<IActionResult> StartAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HearthWork.StartFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunPressedAsync(request, _settings, _log, _press, HearthWork.StartFunctionName, context.CancellationToken);

    // list_memory_files, MCP tool: the memory files Hearth holds.
    [Function(HearthWork.ListMemoryFilesFunctionName)]
    public Task<IActionResult> ListMemoryFilesAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HearthWork.ListMemoryFilesFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, HearthWork.ListMemoryFilesFunctionName, _work.ListMemoryFilesAsync, context.CancellationToken, adminOnly: true);

    // read_memory_file, MCP tool: one part of one memory file, as Hearth holds it.
    [Function(HearthWork.ReadMemoryFileFunctionName)]
    public Task<IActionResult> ReadMemoryFileAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HearthWork.ReadMemoryFileFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, HearthWork.ReadMemoryFileFunctionName, _work.ReadMemoryFileAsync, context.CancellationToken, adminOnly: true);

    // write_memory_file, MCP tool: one part of a memory file, for Hearth to keep.
    [Function(HearthWork.WriteMemoryFileFunctionName)]
    public Task<IActionResult> WriteMemoryFileAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HearthWork.WriteMemoryFileFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, HearthWork.WriteMemoryFileFunctionName, _work.WriteMemoryFileAsync, context.CancellationToken, adminOnly: true);

    // run_hearth_job, MCP tool: one named job Hearth does, never a command.
    [Function(HearthWork.RunJobFunctionName)]
    public Task<IActionResult> RunJobAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HearthWork.RunJobFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, HearthWork.RunJobFunctionName, _work.RunJobAsync, context.CancellationToken, adminOnly: true);

    // list_hearth_photos, MCP tool: a page of the pictures in Hearth's Photos folder, for the web page alone, since a chat would hand them to a model.
    [Function(HearthPhotos.ListFunctionName)]
    public Task<IActionResult> ListPhotosAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HearthPhotos.ListFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunPageAsync(request, _settings, _log, HearthPhotos.ListFunctionName, _work.ListPhotosAsync, null, context.CancellationToken, gatewayOnly: Gateway);

    // get_hearth_photo, MCP tool: one of those pictures, large, for the web page alone.
    [Function(HearthPhotos.GetFunctionName)]
    public Task<IActionResult> GetPhotoAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HearthPhotos.GetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunPageAsync(request, _settings, _log, HearthPhotos.GetFunctionName, _work.GetPhotoAsync, null, context.CancellationToken, gatewayOnly: Gateway);

    // take_hearth_work, private, run by Hearth's service: the oldest request still wanted.
    [Function(HearthWork.TakeFunctionName)]
    [Description("Private, run by Hearth's service: the oldest request still wanted of it.")]
    public Task<IActionResult> TakeAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HearthWork.TakeFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, HearthWork.TakeFunctionName, (body, token) => _work.TakeAsync(Signed(request, body), token), context.CancellationToken, adminOnly: false);

    // complete_hearth_work, private, run by Hearth's service: its answer to one request.
    [Function(HearthWork.CompleteFunctionName)]
    [Description("Private, run by Hearth's service: its answer to one request.")]
    public Task<IActionResult> CompleteAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HearthWork.CompleteFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, HearthWork.CompleteFunctionName, (body, token) => _work.CompleteAsync(Signed(request, body), token), context.CancellationToken, adminOnly: false);

    private static System.Text.Json.Nodes.JsonObject Signed(HttpRequest request, System.Text.Json.Nodes.JsonObject body)
        => HearthWork.WithSignedNumber(body, request.Headers[HearthWork.SignedNumberHeader].ToString());
}
