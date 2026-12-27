using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using maas.Data;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace maas.Service;

// The loop that runs TakeHearthWork on Hearth beside the service's passes, since a pass comes every five minutes and eve waits thirty seconds.
public sealed class PollHearthWork(
    string route,
    Func<string, string, string?> token,
    Func<CancellationToken, Task<JsonObject>> status,
    HttpClient http,
    HearthStop stop,
    Func<int, string, CancellationToken, Task<string>>? gather,
    KeepMemoryFiles files,
    RunHearthJob jobs,
    Action restart,
    ILogger<PollHearthWork> logger) : BackgroundService
{
    // The number eve last gave, signed into the next token; none until the first answer, whose call is handed no work for it.
    private string _number = "";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                var (answered, body) = await CallAsync(HearthWork.TakeFunctionName, new JsonObject(), stoppingToken);
                stop.Hear(answered, body);
                JsonObject? work = answered == HttpStatusCode.OK ? TakeHearthWork.ReadWork(body) : null;
                if (work is not null)
                {
                    string? id = work[HearthWork.IdField]?.GetValue<string>();
                    JsonNode answer = await TakeHearthWork.AnswerAsync(work, status, stoppingToken, gather, files, jobs);
                    var (completed, _) = await CallAsync(HearthWork.CompleteFunctionName, new JsonObject { [HearthWork.IdField] = id, [HearthWork.AnswerField] = answer }, stoppingToken);
                    logger.LogInformation("Hearth work {Id}: {Job} answered, {Status}", id, work[HearthWork.JobField]?.ToString(), (int)completed);
                    // Only once eve has heard it, and the task Windows keeps starts it again.
                    if (completed == HttpStatusCode.OK && RunHearthJob.AsksRestart(answer))
                    {
                        restart();
                        return;
                    }
                }
                else if (answered != HttpStatusCode.OK)
                    logger.LogWarning("Hearth work: the door answered {Status}", (int)answered);
                wait = TakeHearthWork.NextWait(answered, work is not null);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException or UnauthorizedAccessException && !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Hearth work: {Detail}", exception.Message);
                wait = TakeHearthWork.FailedWait;
            }
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, stoppingToken);
        }
    }

    private async Task<(HttpStatusCode Status, string Body)> CallAsync(string function, JsonObject body, CancellationToken cancellationToken)
    {
        string bearer = token(route, _number) ?? throw new InvalidOperationException("this device has no key yet; Make Device Key makes it");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{route}/{function}/invoke")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var response = await http.SendAsync(request, cancellationToken);
        string answer = await response.Content.ReadAsStringAsync(cancellationToken);
        if (response.StatusCode == HttpStatusCode.OK && TakeHearthWork.ReadNumber(answer) is { } number)
            _number = number;
        return (response.StatusCode, answer);
    }
}
