using System;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using maas.Diagnostics;


namespace maas.Deploy;

// Private: runs one Deploy All row, and once more when the first try failed on the transport, since one slow or dropped ARM call is not a verdict on the row,
// or when Data Explorer was stopped under it. Rows are probe-then-write and safe to run twice; any other refusal or failed result is an answer.
internal static class RetryDeployStep
{
    // resumed says whether Data Explorer had stopped, answering once it runs again; it is asked after any failure, since a row may report the stop as its own.
    public static async Task<T> RunAsync<T>(Func<Task<T>> run, Action<Exception?> onRetry, Func<T, bool>? failed = null, Func<Task<bool>>? resumed = null)
    {
        Exception? reason = null;
        T? result = default;

        try
        {
            result = await run();
            if (failed is null || !failed(result))
                return result;
        }
        catch (Exception ex)
        {
            reason = ex;
        }

        bool stopped = resumed is not null && await resumed();
        if (!stopped && !FailureChain.IsConnectionFailure(reason))
        {
            if (reason is not null)
                ExceptionDispatchInfo.Capture(reason).Throw();
            return result!;
        }

        onRetry(reason);
        return await run();
    }
}
