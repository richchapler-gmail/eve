using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// The types a node can be, from their rows as they were read in the last minute. A read that fails gives the last ones read, or those eve was built with, so a busy database stops no node being made.
public sealed class NodeTypeReader(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<DateTimeOffset>? now = null, Action<string>? warn = null)
{
    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);
    private volatile Last _last = new(KnownNodeTypes.BuiltWith, DateTimeOffset.MinValue);

    private sealed record Last(KnownNodeTypes Types, DateTimeOffset At);

    public async Task<KnownNodeTypes> ReadAsync(CancellationToken cancellationToken)
    {
        var last = _last;
        if (_now() - last.At < PromptTools.WordsKept)
            return last.Types;
        try
        {
            var types = NodeTypeTable.Read(await query(NodeTypeTable.Query, cancellationToken).ConfigureAwait(false));
            // No rows at all is a table not seeded yet, never a person's wish to have no types.
            _last = new Last(types.Count > 0 ? new KnownNodeTypes(types) : KnownNodeTypes.BuiltWith, _now());
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            warn?.Invoke($"The types a node can be could not be read, so {(last.At == DateTimeOffset.MinValue ? "those eve was built with" : "the last ones read")} are used: {ExceptionText.Of(error)}");
            _last = last with { At = _now() };
        }
        return _last.Types;
    }
}
