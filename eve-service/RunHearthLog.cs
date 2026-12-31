using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using maas.Data;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace maas.Service;

// The loop that sends what Hearth has to say, on its own so nothing waits on it; it calls out only while there is a line to send.
public sealed class RunHearthLog(SendHearthLog log, ILogger<RunHearthLog> logger) : BackgroundService
{
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(10), TryAgain = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = Look;
            // Everything is caught, since an exception left to the host would end the whole service.
            try
            {
                if (await log.SendAsync(stoppingToken))
                    wait = TryAgain;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Hearth's log: {Detail}", exception.Message);
                wait = TryAgain;
            }
            await Task.Delay(wait, stoppingToken);
        }
    }

    // One call through the device door: asked again once with the number eve gives, since the first after a start holds none.
    public static Func<JsonObject, CancellationToken, Task<(HttpStatusCode Status, string Body)>> Caller(HttpClient http, string route, Func<string, string, string?> token)
    {
        string number = "";
        return async (body, cancellationToken) =>
        {
            for (int attempt = 0; ; attempt++)
            {
                string bearer = token(route, number) ?? throw new InvalidOperationException("this device has no key yet");
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{route}/{DeviceLog.FunctionName}/invoke")
                {
                    Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                using var response = await http.SendAsync(request, cancellationToken);
                string answer = await response.Content.ReadAsStringAsync(cancellationToken);
                string? given = response.StatusCode == HttpStatusCode.OK ? TakeHearthWork.ReadNumber(answer) : null;
                if (given is null || given == number || attempt > 0)
                    return (response.StatusCode, answer);
                number = given;
                // One already taken gives a new number too, and is not sent twice.
                if (answer.Contains($"\"{DeviceLog.LoggedField}\"", StringComparison.Ordinal))
                    return (response.StatusCode, answer);
            }
        };
    }
}
