using System.ComponentModel;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace maas.Functions;

// The home backup's two routes, which only Hearth's service reaches through the gateway's device route, and the one eve's service logs by; none is an MCP tool.
public sealed class HomeBackupFunctions
{
    private readonly HomeBackup _backup;
    private readonly SendDeviceLog _deviceLog;
    private readonly FunctionSettings _settings;
    private readonly ILogger<HomeBackupFunctions> _log;

    public HomeBackupFunctions(HomeBackup backup, SendDeviceLog deviceLog, FunctionSettings settings, ILogger<HomeBackupFunctions> log)
    {
        _backup = backup;
        _deviceLog = deviceLog;
        _settings = settings;
        _log = log;
    }

    // list_backup_files, private, run by Hearth's service: the night's signed list.
    [Function(HomeBackup.ListFunctionName)]
    [Description("Private, run by Hearth's service: the night's signed list of backup files.")]
    public Task<IActionResult> ListAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HomeBackup.ListFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, HomeBackup.ListFunctionName, (body, token) => _backup.ListAsync(Principal(request), Signed(request, body), token), context.CancellationToken, adminOnly: false);

    // read_backup_file, private, run by Hearth's service: one locked piece of one file on the list.
    [Function(HomeBackup.ReadFunctionName)]
    [Description("Private, run by Hearth's service: one locked piece of one file on the signed list.")]
    public Task<IActionResult> ReadAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + HomeBackup.ReadFunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, HomeBackup.ReadFunctionName, (body, token) => _backup.ReadAsync(Principal(request), Signed(request, body), token), context.CancellationToken, adminOnly: false);

    // send_device_log, private, run by eve's service on a device: what it has to say, for Logs.
    [Function(DeviceLog.FunctionName)]
    [Description("Private, run by eve's service on a device: the lines it has to say, each a row in Logs from that device.")]
    public Task<IActionResult> LogAsync(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = maas.Providers.FunctionAppRoutes.FunctionsItem + "/" + DeviceLog.FunctionName + "/invoke")] HttpRequest request,
        FunctionContext context)
        => AnswerHttpInvoke.RunNodeAsync(request, _settings, _log, DeviceLog.FunctionName, (body, token) => _deviceLog.RunAsync(Principal(request), Signed(request, body), token), context.CancellationToken, adminOnly: false);

    // The platform's own word for who is calling.
    private static string Principal(HttpRequest request) => request.Headers[CheckCaller.PrincipalHeader].ToString();

    private static System.Text.Json.Nodes.JsonObject Signed(HttpRequest request, System.Text.Json.Nodes.JsonObject body)
        => HearthWork.WithSignedNumber(body, request.Headers[HearthWork.SignedNumberHeader].ToString());
}
