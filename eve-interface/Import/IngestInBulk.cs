using System.Threading;
using System.Threading.Tasks;
using maas.Data;

using maas.Deploy;

namespace maas.Import;

// The desktop's Import following an asynchronous Data Explorer command, signed in as the person, through the one operation follower.
public static class IngestInBulk
{
    public static Task RunAsync(DataExplorerClient kusto, string description, string command, IDeployStepLog log, CancellationToken cancellationToken)
        => FollowDataExplorerOperation.RunAsync(kusto.ShowAsync, description, command, log.Detail, cancellationToken);
}
