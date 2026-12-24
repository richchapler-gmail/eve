using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;
using maas.Data;

namespace maas.Functions;

// add_photo's, find_photos', get_photo's and set_portrait's HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as the photos are the owner's.
public sealed class PhotoFunctions
{
    private readonly Photos _photos;
    private readonly FunctionSettings _settings;
    private readonly ILogger<PhotoFunctions> _log;

    public PhotoFunctions(Photos photos, FunctionSettings settings, ILogger<PhotoFunctions> log)
    {
        _photos = photos;
        _settings = settings;
        _log = log;
    }

    [Function(PhotosTable.AddFunctionName)]
    public Task<IActionResult> AddAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + PhotosTable.AddFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, PhotosTable.AddFunctionName, _photos.AddAsync, context.CancellationToken, adminOnly: true);

    [Function(PhotosTable.FindFunctionName)]
    public Task<IActionResult> FindAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + PhotosTable.FindFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, PhotosTable.FindFunctionName, _photos.FindAsync, context.CancellationToken, adminOnly: true);

    [Function(PhotosTable.GetFunctionName)]
    public Task<IActionResult> GetAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + PhotosTable.GetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, PhotosTable.GetFunctionName, _photos.GetAsync, context.CancellationToken, adminOnly: true);

    [Function(GraphPortraits.SetFunctionName)]
    public Task<IActionResult> SetPortraitAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + GraphPortraits.SetFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, GraphPortraits.SetFunctionName, _photos.SetPortraitAsync, context.CancellationToken, adminOnly: true);
}
