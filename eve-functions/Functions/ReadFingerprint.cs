using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// Which Eve a trial plays against, read once at the start of each pass of it.
public sealed record TrialFingerprint(string FunctionBuild, string InstructionSha256);

// read_fingerprint: receives nothing; returns the function build and the instruction hash.
// eve-documentation/DECISIONS.md#decision-run-evaluation-orchestrates-pieces-that-know-no-trial-tables
public sealed class ReadFingerprint
{
    private readonly string _functionBuild;

    public ReadFingerprint(string functionBuild) => _functionBuild = functionBuild ?? string.Empty;

    public Task<TrialFingerprint> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new TrialFingerprint(_functionBuild, GenerateModelCall.InstructionSha256));
    }
}
