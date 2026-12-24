using maas.Data;

namespace maas.Service;

// The questions waiting on the owner, read as the panel opens and not on a timer, since each read wakes eve's database and nobody is looking.
public sealed class ReadApprovals(string deployExecutable, string tenantId, string subscriptionId)
{
    public const string Name = "Read Approvals";

    // A failure goes on the Errors tab beside the jobs', and the questions last read stay.
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            var finished = await RunDeploy.RunAsync(deployExecutable, tenantId, subscriptionId, ["approvals"], cancellationToken);
            if (finished.ExitCode != 0)
                throw new InvalidOperationException(DeployPersonRows.Reason(finished.Error) ?? DeployPersonRows.Reason(finished.Output) ?? $"eve-deploy approvals exited {finished.ExitCode}");
            ServiceState.SetApprovals(ApprovalList.Read(finished.Output) ?? throw new InvalidOperationException("eve-deploy approvals gave no list"));
            ServiceState.Record([new JobResult(Name, true, string.Empty)]);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ServiceState.Record([new JobResult(Name, false, exception.Message)]);
        }
    }
}
