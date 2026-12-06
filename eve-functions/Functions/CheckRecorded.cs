using System;
using System.Threading;
using System.Threading.Tasks;

namespace eve.Functions;

// check_recorded: receives a turn id and returns whether Transcripts holds it, or names the last turn any trial said since the last purge.
// eve-documentation/DECISIONS.md#decision-run-evaluation-orchestrates-pieces-that-know-no-trial-tables
public sealed class CheckRecorded
{
    private readonly Func<string, CancellationToken, Task<bool>> _isRecorded;
    private readonly Func<CancellationToken, Task<string?>>? _readLastTrialTurn;

    public CheckRecorded(Func<string, CancellationToken, Task<bool>> isRecorded, Func<CancellationToken, Task<string?>>? readLastTrialTurn = null)
    {
        _isRecorded = isRecorded ?? throw new ArgumentNullException(nameof(isRecorded));
        _readLastTrialTurn = readLastTrialTurn;
    }

    public Task<bool> CheckAsync(string turnId, CancellationToken cancellationToken)
        => _isRecorded(turnId, cancellationToken);

    // Null when nothing names one, or when the app was built without the read: then there is nothing to wait for.
    public async Task<string?> LastTrialTurnAsync(CancellationToken cancellationToken)
        => _readLastTrialTurn is null ? null : await _readLastTrialTurn(cancellationToken).ConfigureAwait(false);
}
