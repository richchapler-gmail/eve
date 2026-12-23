using System;
using System.Threading.Tasks;
using maas.Diagnostics;


namespace maas.Deploy;

// Private: runs one Deploy All row, and once more when the first try failed on the transport, since one slow or dropped ARM call is not a verdict on the row.
// Rows are probe-then-write and safe to run twice; a refusal or a failed result is an answer and is not asked again.
internal static class RetryDeployStep
{
    public static async Task<T> RunAsync<T>(Func<Task<T>> run, Action<Exception> onRetry)
    {
        try
        {
            return await run();
        }
        catch (Exception ex) when (FailureChain.IsConnectionFailure(ex))
        {
            onRetry(ex);
            return await run();
        }
    }
}
