using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// add_user's HTTP entry point, on the route Eve MCP's tool calls; an admin's alone, as who may use eve is the owner's to say.
public sealed class AddUserFunctions
{
    private readonly AddUser _addUser;
    private readonly FunctionSettings _settings;
    private readonly ILogger<AddUserFunctions> _log;

    public AddUserFunctions(AddUser addUser, FunctionSettings settings, ILogger<AddUserFunctions> log)
    {
        _addUser = addUser;
        _settings = settings;
        _log = log;
    }

    // add_user, MCP tool: one Entra account made and put in Eve Users, from the Users page or a chat.
    [Function(AddUser.FunctionName)]
    public Task<IActionResult> AddAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + AddUser.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, AddUser.FunctionName, _addUser.RunAsync, context.CancellationToken, adminOnly: true);
}
