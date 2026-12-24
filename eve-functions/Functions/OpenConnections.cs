using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;

namespace maas.Functions;

// Private: signs in to each service a question needs and opens a connection to it, before the question asks. A new worker starts after a few quiet
// minutes, so the first question paid for both. decision-a-first-question-waits-for-no-sign-in-and-no-cache-write
public static class OpenConnections
{
    // Past this a sign-in or connection is left to the call that needs it, since that call waits on the same token.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    // Never throws: a service that cannot be reached is reported by the call that needs it, in its own words.
    public static Task RunAsync(HttpClient http, TokenCredential credential, IReadOnlyList<(string? Uri, string Scope)> services)
        => Task.WhenAll(services.Where(service => System.Uri.TryCreate(service.Uri, UriKind.Absolute, out _)).SelectMany(service => new[]
        {
            Task.Run(() => TryAsync(async token => await credential.GetTokenAsync(new TokenRequestContext([service.Scope]), token).ConfigureAwait(false))),
            // The site's root, asked with no token: whatever it answers, the connection is open and kept for the question.
            Task.Run(() => TryAsync(async token =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, new Uri(new Uri(service.Uri!), "/"));
                using var response = await http.SendAsync(request, token).ConfigureAwait(false);
            })),
        }));

    private static async Task TryAsync(Func<CancellationToken, Task> open)
    {
        try
        {
            using var limit = new CancellationTokenSource(Limit);
            await open(limit.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }
}
