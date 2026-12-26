using maas.Data;

namespace maas.Service;

// The questions waiting on the owner, read as the panel opens and not on a timer, since each read wakes eve's database and nobody is looking; and
// his press of Yes or No on one.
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

    // One press of Yes or No. The list is read again either way, since a refusal means it has changed.
    public async Task<string?> AnswerAsync(Approval shown, bool yes, CancellationToken cancellationToken)
    {
        string? failure = await SendAsync(shown, yes, cancellationToken);
        await RunAsync(cancellationToken);
        return failure;
    }

    // Null once eve has said it is saved; otherwise why not, shown under the question, which stays. Approve All reads the list once, after the last.
    public async Task<string?> SendAsync(Approval shown, bool yes, CancellationToken cancellationToken)
    {
        string? failure = null;
        try
        {
            var finished = await RunDeploy.RunAsync(deployExecutable, tenantId, subscriptionId, ["answer-approval", ApprovalList.Answer(shown, yes)], cancellationToken);
            if (finished.ExitCode != 0)
                failure = DeployPersonRows.Reason(finished.Error) ?? $"Not saved: eve-deploy answer-approval exited {finished.ExitCode}";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failure = $"Not saved: {exception.Message}";
        }
        if (failure is null)
            ServiceState.SetApprovals([.. ServiceState.Approvals.Where(approval => approval.ItemId != shown.ItemId)]);
        return failure;
    }
}
