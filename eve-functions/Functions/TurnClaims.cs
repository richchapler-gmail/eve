using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// Which turns follow_bronze has in hand and has just finished, one small list in storage. The hub hands a batch over again within seconds when the app grows, and a row it wrote takes half a minute
// to land, so Data Explorer can't yet say the turn was made. decision-silver-follows-bronze
public sealed class TurnClaims
{
    public const string ContainerName = "turns-followed";
    private const string ListId = "turns";

    // A holder that says nothing for this long has died, since one turn takes a minute or two.
    public static readonly TimeSpan LongestHeld = TimeSpan.FromMinutes(10);
    // By then the turn's own rows say it was made.
    public static readonly TimeSpan Remembered = TimeSpan.FromHours(1);
    public static readonly TimeSpan BetweenLooks = TimeSpan.FromSeconds(10);

    public enum Standing { Taken, Held, Finished }

    private sealed record Claim(DateTimeOffset At, bool Finished);

    private readonly IReadingStore _store;
    private readonly Func<DateTimeOffset> _now;

    public TurnClaims(IReadingStore store, Func<DateTimeOffset>? now = null)
    {
        _store = store;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    // Taken when the turn is now this caller's to make; Finished when somebody just made it; one another is making is waited for, in case it is given back.
    public async Task<Standing> TakeAsync(string turnId, Func<TimeSpan, CancellationToken, Task>? wait, CancellationToken cancellationToken)
    {
        while (true)
        {
            var standing = Standing.Held;
            await ChangeAsync(claims =>
            {
                standing = !claims.TryGetValue(turnId, out var claim) || (!claim.Finished && _now() - claim.At > LongestHeld) ? Standing.Taken : claim.Finished ? Standing.Finished : Standing.Held;
                if (standing != Standing.Taken)
                    return false;
                claims[turnId] = new Claim(_now(), false);
                return true;
            }, cancellationToken).ConfigureAwait(false);
            if (standing != Standing.Held)
                return standing;
            await (wait ?? Task.Delay)(BetweenLooks, cancellationToken).ConfigureAwait(false);
        }
    }

    // Finished keeps the turn from being made again; otherwise it is given back for whoever is handed it next.
    public Task EndAsync(string turnId, bool finished, CancellationToken cancellationToken)
        => ChangeAsync(claims =>
        {
            if (!finished)
                return claims.Remove(turnId);
            claims[turnId] = new Claim(_now(), true);
            return true;
        }, cancellationToken);

    // The list read, changed and written back, again from the start when another wrote it meanwhile.
    private async Task ChangeAsync(Func<Dictionary<string, Claim>, bool> change, CancellationToken cancellationToken)
    {
        while (true)
        {
            var kept = await _store.ReadAsync(ListId, cancellationToken).ConfigureAwait(false);
            var claims = (kept is { } list ? JsonSerializer.Deserialize<Dictionary<string, Claim>>(list.Text) ?? [] : [])
                .Where(each => _now() - each.Value.At < Remembered).ToDictionary(each => each.Key, each => each.Value, StringComparer.Ordinal);
            if (!change(claims) || await _store.WriteAsync(ListId, JsonSerializer.Serialize(claims), kept?.Version, cancellationToken).ConfigureAwait(false) is not null)
                return;
        }
    }
}
