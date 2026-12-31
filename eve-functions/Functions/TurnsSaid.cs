using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Which turns were just said, by id and time and none of their words. A turn takes 10 to 35 seconds to land in Data Explorer, so one said soon after it would be shown an
// older one as the turn before. decision-a-memory-is-made-with-what-was-said-around-it
public sealed class TurnsSaid
{
    private const string ListId = "said";

    // A turn not landed by then is not coming, or its place is better left empty than waited for.
    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan BetweenLooks = TimeSpan.FromSeconds(5);
    // By then a turn has landed or never will.
    public static readonly TimeSpan Remembered = TimeSpan.FromHours(1);

    public sealed record Said(string UserId, string ConversationId, DateTimeOffset At, DateTimeOffset Noted);

    // What waiting found: the time of the newest turn before that never landed, null when every one is there, and how long it took.
    public sealed record Wait(DateTimeOffset? Missing, TimeSpan Waited)
    {
        // An older turn never stands in for one that is missing, so only what was said after it is shown.
        public bool Shows(DateTimeOffset said) => Missing is not { } missing || said > missing;
    }

    private readonly IReadingStore _store;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _pause;

    public TurnsSaid(IReadingStore store, Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<DateTimeOffset>? now = null, Func<TimeSpan, CancellationToken, Task>? pause = null)
    {
        _store = store;
        _query = query;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _pause = pause ?? Task.Delay;
    }

    private bool Recent(Said turn) => _now() - turn.Noted < Remembered;

    public Task NoteAsync(IReadOnlyList<(string TurnId, string UserId, string ConversationId, DateTimeOffset At)> turns, CancellationToken cancellationToken)
        => turns.Count == 0 ? Task.CompletedTask : KeptList.ChangeAsync<Said>(_store, ListId, Recent, said =>
        {
            foreach (var turn in turns)
                said[turn.TurnId] = new Said(turn.UserId, turn.ConversationId, turn.At, _now());
            return true;
        }, cancellationToken);

    // How many turns before are to be shown, read first, so nothing is waited for when none are.
    public async Task<int> CountAsync(RecallRankSetting padding, CancellationToken cancellationToken)
        => padding.Count(await _query(padding.LiveQuery, cancellationToken).ConfigureAwait(false));

    // Waits for the `most` turns said just before this one to land, of its conversation alone when it names one; those in `held` are in hand already.
    public async Task<Wait> BeforeAsync(string userId, string conversationId, string turnId, DateTimeOffset at, int most, IReadOnlyList<DateTimeOffset> held, CancellationToken cancellationToken)
    {
        if (most <= 0)
            return new Wait(null, TimeSpan.Zero);
        var before = (await KeptList.ReadAsync<Said>(_store, ListId, Recent, cancellationToken).ConfigureAwait(false))
            .Where(turn => turn.Key != turnId && turn.Value.UserId == userId && turn.Value.At < at && (conversationId.Trim().Length == 0 || turn.Value.ConversationId == conversationId.Trim()))
            .OrderByDescending(turn => turn.Value.At).Take(most).Where(turn => !held.Contains(turn.Value.At)).ToDictionary(turn => turn.Key, turn => turn.Value.At, StringComparer.Ordinal);
        var waited = TimeSpan.Zero;
        while (before.Count > 0)
        {
            foreach (var row in await _query(LandedQuery(before), cancellationToken).ConfigureAwait(false))
                before.Remove(row.Text("TranscriptId") ?? string.Empty);
            if (before.Count == 0 || waited >= LongestWait)
                break;
            await _pause(BetweenLooks, cancellationToken).ConfigureAwait(false);
            waited += BetweenLooks;
        }
        return new Wait(before.Count == 0 ? null : before.Values.Max(), waited);
    }

    public static string LandedQuery(IReadOnlyDictionary<string, DateTimeOffset> turns)
        => $"{EveTables.Transcripts} | where Timestamp >= {KustoText.Time(turns.Values.Min())} and TranscriptId in ({string.Join(", ", turns.Keys.Select(KustoText.Quote))}) | distinct TranscriptId";
}
