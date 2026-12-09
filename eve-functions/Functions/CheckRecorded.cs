using System;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// check_recorded: receives a turn id and returns whether Transcripts holds it.
// eve-documentation/DECISIONS.md#decision-run-evaluation-orchestrates-pieces-that-know-no-trial-tables
public sealed class CheckRecorded
{
    private readonly Func<string, CancellationToken, Task<bool>> _isRecorded;

    public CheckRecorded(Func<string, CancellationToken, Task<bool>> isRecorded)
        => _isRecorded = isRecorded ?? throw new ArgumentNullException(nameof(isRecorded));

    public Task<bool> CheckAsync(string turnId, CancellationToken cancellationToken)
        => _isRecorded(turnId, cancellationToken);
}
