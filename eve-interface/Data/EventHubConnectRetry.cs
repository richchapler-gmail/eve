using System;
using System.Net.Sockets;

namespace maas.Data;

// Which failures to reach the Event Hub are worth asking again: a refused sign-in, a name the network could not resolve, a dropped connection,
// or one the client calls transient. A namespace or hub that does not exist, or a role not held, fails the same way every time.
public static class EventHubConnectRetry
{
    public static bool Retries(Exception exception)
    {
        for (Exception? at = exception; at is not null; at = at.InnerException)
        {
            switch (at)
            {
                case global::Azure.Identity.AuthenticationFailedException:
                case SocketException:
                case TimeoutException:
                case global::Azure.Messaging.EventHubs.EventHubsException { IsTransient: true }:
                    return true;
            }
        }
        return false;
    }
}
