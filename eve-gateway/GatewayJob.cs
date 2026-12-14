namespace maas.Gateway;

// One thing only this machine can do, such as reading a folder; the gateway runs each in turn and reports what each did.
public interface IGatewayJob
{
    string Name { get; }

    Task RunAsync(CancellationToken cancellationToken);
}

public sealed record JobResult(string Name, bool Succeeded, string Detail);

// A pass over every job, apart from hosting so it is tested on its own: a job that fails is reported and the rest still run.
public static class RunPass
{
    public static async Task<IReadOnlyList<JobResult>> RunAsync(IEnumerable<IGatewayJob> jobs, CancellationToken cancellationToken)
    {
        var results = new List<JobResult>();
        foreach (var job in jobs)
        {
            try
            {
                await job.RunAsync(cancellationToken);
                results.Add(new JobResult(job.Name, true, string.Empty));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                results.Add(new JobResult(job.Name, false, exception.Message));
            }
        }
        return results;
    }
}
