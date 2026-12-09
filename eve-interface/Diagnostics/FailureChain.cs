using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;

namespace maas.Diagnostics;

// What actually went wrong, not what wrapped it, since .NET often puts the reason levels below "see inner exception".
// Every place that turns an exception into words for a person goes through here: eve-documentation/DECISIONS.md#incident-see-inner-exception-is-not-a-diagnosis.
public static class FailureChain
{
    // One link's worth of words. Long enough for an Azure detail line, short enough that three links
    // still read as a sentence.
    private const int PerLink = 200;

    // The phrases a wrapper ends with to send the reader somewhere else. They are cut because the
    // place they point at is the next link, which is now printed right after them.
    private static readonly string[] Referrals =
    [
        ", see inner exception.",
        ", see inner exception",
        " See the inner exception for details.",
        " See the inner exception for more details.",
        "See the inner exception for details.",
        "See inner exception for details."
    ];

    // The whole chain, outermost first, in plain words. A link whose words were already said is
    // skipped, because a wrapper that copies its inner message is noise rather than a second cause.
    public static string Describe(Exception? exception)
        => DescribeCore(exception, truncateLinks: true);

    public static string DescribeComplete(Exception? exception)
        => DescribeCore(exception, truncateLinks: false);

    private static string DescribeCore(Exception? exception, bool truncateLinks)
    {
        if (exception is null)
            return string.Empty;

        var links = new List<string>();

        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            string line = Link(current, truncateLinks);

            if (line.Length == 0)
                continue;

            bool alreadySaid = false;
            foreach (string said in links)
            {
                if (said.Contains(line, StringComparison.Ordinal) || line.Contains(said, StringComparison.Ordinal))
                {
                    alreadySaid = true;
                    break;
                }
            }

            if (!alreadySaid)
                links.Add(line);
        }

        return links.Count == 0 ? exception.GetType().Name : string.Join(", caused by ", links);
    }

    // The chain with a lead-in, for a caller that is naming the thing that failed as well as why.
    public static string Describe(string subject, Exception? exception)
    {
        string chain = Describe(exception);
        return chain.Length == 0 ? subject : $"{subject}: {chain}";
    }

    // A failure of the connection rather than an answer from the service, matched on type through the whole chain.
    // A refusal, a 404 or a bad request is an answer, and asking again only gets the same one.
    public static bool IsConnectionFailure(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is HttpRequestException or IOException or SocketException or AuthenticationException or TimeoutException)
                return true;
        }

        return false;
    }

    private static string Link(Exception exception, bool truncate)
    {
        // Routine descriptions stay compact; dependency diagnostics retain the complete message.
        string line = truncate ? exception.Message.Split('\n')[0].Trim() : exception.Message.Trim();

        foreach (string referral in Referrals)
        {
            if (line.EndsWith(referral, StringComparison.OrdinalIgnoreCase))
            {
                line = line[..^referral.Length].TrimEnd();
                break;
            }
        }

        line = line.TrimEnd('.', ' ');

        return truncate && line.Length > PerLink ? line[..PerLink] + "..." : line;
    }
}
