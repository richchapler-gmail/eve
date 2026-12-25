using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// add_user's and list_users' HTTP entry points, on the routes Eve MCP's tools call; an admin's alone, as who may use eve is the owner's to say.
public sealed class UsersFunctions
{
    private readonly OwnerPress _press;
    private readonly ListUsers _listUsers;
    private readonly FunctionSettings _settings;
    private readonly ILogger<UsersFunctions> _log;

    public UsersFunctions(OwnerPress press, ListUsers listUsers, FunctionSettings settings, ILogger<UsersFunctions> log)
    {
        _press = press;
        _listUsers = listUsers;
        _settings = settings;
        _log = log;
    }

    // add_user, MCP tool: one Entra account made and put in Eve Users, by a press on the web page; a chat only asks.
    [Function(AddUser.FunctionName)]
    public Task<IActionResult> AddAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + AddUser.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunPressedAsync(request, _settings, _log, _press, AddUser.FunctionName, context.CancellationToken);

    // list_users, MCP tool: everybody who has used eve and when, from the Users page or a chat.
    [Function(ListUsers.FunctionName)]
    public Task<IActionResult> ListAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + ListUsers.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, ListUsers.FunctionName, _listUsers.ListAsync, context.CancellationToken, adminOnly: true);
}
