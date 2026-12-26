using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using maas.Data;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace maas.Service;

// The loop that runs KeepBackup, on its own rather than in the service's pass, so a slow or failing backup holds up no other job.
public sealed class RunBackup(
    string drive,
    string route,
    Func<string, string, string?> token,
    Func<string?> held,
    long mostBytes,
    ILogger<RunBackup> logger) : BackgroundService
{
    private static readonly TimeSpan Look = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Each call has its own wait, so the client sets none; the largest answer is the list.
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 64 * 1024 * 1024 };
        var backup = new KeepBackup(drive, (function, body, number, wait, cancellation) => CallAsync(http, function, body, number, wait, cancellation), held, () => DateTimeOffset.Now,
            mostBytes, KeepBackup.LeastFreeBytes, () => new DriveInfo(drive).AvailableFreeSpace, Task.Delay, line => logger.LogInformation("{Line}", line));
        while (!stoppingToken.IsCancellationRequested)
        {
            // Everything is caught, since an exception left to the host would end the whole service.
            try
            {
                ServiceState.SetBackup(backup.DescribeLastBackup());
                await backup.RunDueAsync(stoppingToken);
                ServiceState.SetBackup(backup.DescribeLastBackup());
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Home backup: {Detail}", exception.Message);
            }
            await Task.Delay(Look, stoppingToken);
        }
    }

    private async Task<(HttpStatusCode Status, string Body)> CallAsync(HttpClient http, string function, JsonObject body, string number, TimeSpan wait, CancellationToken cancellationToken)
    {
        string bearer = token(route, number) ?? throw new InvalidOperationException("this device has no key yet");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(wait);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{route}/{function}/invoke")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var response = await http.SendAsync(request, limit.Token);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(limit.Token));
    }
}
