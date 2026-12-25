using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// One speaker's words asked of the model that cuts them into chunks. fnGenerate never sends twice, so the one more ask is made here, and only
// when its failure says a later ask may be answered: nothing asks for these words again, and unasked they are never remembered.
public static class AskForSummary
{
    // Long enough for an overloaded model to clear, short enough that the turns waiting in the same batch do not notice.
    public static readonly TimeSpan RetryWait = TimeSpan.FromSeconds(2);

    public static async Task<(string Summary, string Error)> RunAsync(
        Func<GenerateArguments, CancellationToken, Task<JsonObject>> generate, GenerateArguments arguments, CancellationToken cancellationToken, TimeSpan? wait = null)
    {
        ArgumentNullException.ThrowIfNull(generate);
        try
        {
            var output = await generate(arguments, cancellationToken).ConfigureAwait(false);
            if (!JsonKinds.IsTruthy(output["ok"]) && JsonKinds.IsTruthy(output["failure"]?["retryable"]))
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
