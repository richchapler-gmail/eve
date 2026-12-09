using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// A 429 is Data Explorer refusing a command before it runs, so sending it again cannot write a row twice: eve-documentation/DECISIONS.md#platform-kusto-throttles-a-command-before-it-runs
// Costs writes stay on one send; this is for the writes a trial's arms make at once.
public static class KustoThrottle
{
    public const int Throttled = 429;

    // About a minute of waiting in all, because a throttled append has succeeded about ten seconds later.
    public static readonly IReadOnlyList<TimeSpan> Waits =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(20),
        TimeSpan.FromSeconds(25),
    ];

    // Sends again only on 429; any other answer, success or failure, comes back as it is, and the last 429 comes back when the waits run out.
    public static async Task<KustoReply> SendAsync(
        Func<CancellationToken, Task<KustoReply>> send,
        CancellationToken cancellationToken,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(send);
        delay ??= static (wait, token) => Task.Delay(wait, token);

        var reply = await send(cancellationToken).ConfigureAwait(false);
        foreach (var wait in Waits)
        {
            if (reply.Status != Throttled)
                return reply;

            await delay(wait, cancellationToken).ConfigureAwait(false);
            reply = await send(cancellationToken).ConfigureAwait(false);
        }

        return reply;
    }
}
