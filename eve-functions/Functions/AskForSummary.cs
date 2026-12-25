using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// One speaker's words asked of the model that cuts them into chunks. fnGenerate never sends twice, so it is asked again here, and only
// when its failure says a later ask may be answered: nothing asks for these words again, and unasked they are never remembered.
public static class AskForSummary
{
    // Long enough for an overloaded model to clear, short enough that the turns waiting in the same batch do not notice.
    public static readonly TimeSpan RetryWait = TimeSpan.FromSeconds(2);

    // Too many asks at once clears only as those in flight finish, so it is waited out longer and twice, whatever the failure says of itself, each wait
    // a little different so turns refused together do not all ask again together.
    private const string TooManyAtOnce = "concurrent requests";
    private static readonly TimeSpan[] BusyWaits = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)];
    private static readonly TimeSpan MostSpread = TimeSpan.FromSeconds(2);

    private static bool IsTooManyAtOnce(JsonObject output)
        => !JsonKinds.IsTruthy(output["ok"]) && JsonKinds.StringOrNull(output["failure"]?["message"])?.Contains(TooManyAtOnce, StringComparison.OrdinalIgnoreCase) == true;

    public static async Task<(string Summary, string Error)> RunAsync(
        Func<GenerateArguments, CancellationToken, Task<JsonObject>> generate, GenerateArguments arguments, CancellationToken cancellationToken, TimeSpan? wait = null)
    {
        ArgumentNullException.ThrowIfNull(generate);
        try
        {
            var output = await generate(arguments, cancellationToken).ConfigureAwait(false);
            if (IsTooManyAtOnce(output))
            {
                foreach (var pause in BusyWaits)
                {
                    await Task.Delay(wait ?? pause + MostSpread * Random.Shared.NextDouble(), cancellationToken).ConfigureAwait(false);
                    output = await generate(arguments, cancellationToken).ConfigureAwait(false);
                    if (!IsTooManyAtOnce(output))
                        break;
                }
            }
            else if (!JsonKinds.IsTruthy(output["ok"]) && JsonKinds.IsTruthy(output["failure"]?["retryable"]))
            {
                await Task.Delay(wait ?? RetryWait, cancellationToken).ConfigureAwait(false);
                output = await generate(arguments, cancellationToken).ConfigureAwait(false);
            }
            return JsonKinds.IsTruthy(output["ok"])
                ? (JsonKinds.StringOrNull(output["response"]) ?? string.Empty, string.Empty)
                : (string.Empty, JsonKinds.StringOrNull(output["failure"]?["message"]) ?? "the summary's model call failed");
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return (string.Empty, ExceptionText.Of(error));
        }
    }
}
