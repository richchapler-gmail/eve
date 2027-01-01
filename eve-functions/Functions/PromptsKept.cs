using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// The prompts kept as they were said, so send_event gives the turn the id its prompt already has and nothing is made into memory twice. One small list in storage, with a keyed hash of the words
// and never the words, since a row takes half a minute to land and an answer can be quicker. decision-a-prompt-is-kept-the-moment-it-is-said
public sealed class PromptsKept
{
    private const string ListId = "prompts";

    // An answer that takes longer than this is kept whole, as if its prompt had not been.
    public static readonly TimeSpan Remembered = TimeSpan.FromDays(1);
    // The same words asked again this soon, with no answer between, are one prompt sent twice.
    public static readonly TimeSpan SentAgainWithin = TimeSpan.FromMinutes(10);

    // How long a turn waits to hear that its prompt reached the hub, and then that its chunks were made.
    public static readonly TimeSpan LongestToSee = TimeSpan.FromSeconds(6);
    public static readonly TimeSpan LongestToMake = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan BetweenLooks = TimeSpan.FromSeconds(2);

    // Write is the number of the turn's writing. Chunks is null until they are sent, and below zero when they could not be; Steps is how many steps its prompts left, which the answer's follow.
    public sealed record Kept(string UserId, string Words, long Write, DateTimeOffset At)
    {
        public bool Claimed { get; init; }
        public bool Seen { get; init; }
        public int? Chunks { get; init; }
        public int Steps { get; init; }
    }

    public sealed record Entry(string TurnId, Kept Prompt);

    private readonly IReadingStore _store;
    private readonly Func<CancellationToken, Task<string>> _key;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _pause;

    public PromptsKept(IReadingStore store, Func<CancellationToken, Task<string>> key, Func<DateTimeOffset>? now = null, Func<TimeSpan, CancellationToken, Task>? pause = null)
    {
        _store = store;
        _key = key;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _pause = pause ?? Task.Delay;
    }

    private bool Recent(Kept prompt) => _now() - prompt.At < Remembered;

    // Keyed by a secret the app reads from Key Vault, since a short sentence can be guessed from its plain hash by whoever can read the list. A new secret only leaves the day's prompts unclaimed.
    private async Task<Func<string, string>> HashesAsync(string userId, CancellationToken cancellationToken)
    {
        string secret = await _key(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("No key could be read to keep a prompt's hash with.");
        byte[] key = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), "eve prompts kept"u8);
        return words => Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{userId}\n{words.Trim()}")));
    }

    // The id and writing a prompt is kept under; null when the same words are being kept already.
    public async Task<Entry?> OpenAsync(string userId, string words, CancellationToken cancellationToken)
    {
        string hash = (await HashesAsync(userId, cancellationToken).ConfigureAwait(false))(words);
        Entry? opened = null;
        await ChangeAsync(prompts =>
        {
            opened = null;
            if (prompts.Values.Any(prompt => !prompt.Claimed && prompt.UserId == userId && prompt.Words == hash && _now() - prompt.At < SentAgainWithin))
                return false;
            opened = new Entry(Guid.NewGuid().ToString("N"), new Kept(userId, hash, maas.Data.Chunks.WriteAt(_now()), _now()));
            prompts[opened.TurnId] = opened.Prompt;
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return opened;
    }

    // Each of these sayings with the newest prompt of the same words that no turn has taken, or null; taken now, so the same words said again are a turn of their own.
    public async Task<IReadOnlyList<Entry?>> ClaimAsync(string userId, IReadOnlyList<string> said, CancellationToken cancellationToken)
    {
        var claimed = new Entry?[said.Count];
        var hashOf = await HashesAsync(userId, cancellationToken).ConfigureAwait(false);
        await ChangeAsync(prompts =>
        {
            Array.Clear(claimed);
            for (int at = 0; at < said.Count; at++)
            {
                if (said[at].Trim().Length == 0)
                    continue;
                string hash = hashOf(said[at]);
                var found = prompts.Where(prompt => !prompt.Value.Claimed && prompt.Value.UserId == userId && prompt.Value.Words == hash).OrderByDescending(prompt => prompt.Value.At).FirstOrDefault();
                if (found.Key is null)
                    continue;
                prompts[found.Key] = found.Value with { Claimed = true };
                claimed[at] = new Entry(found.Key, prompts[found.Key]);
            }
            return claimed.Any(each => each is not null);
        }, cancellationToken).ConfigureAwait(false);
        return claimed;
    }

    // Everything kept for the people an erase names, so nothing of what they said outlasts it.
    public Task EraseAsync(Func<string, bool> theirs, CancellationToken cancellationToken) => ChangeAsync(prompts =>
    {
        var gone = prompts.Where(prompt => theirs(prompt.Value.UserId)).Select(prompt => prompt.Key).ToList();
        gone.ForEach(turnId => prompts.Remove(turnId));
        return gone.Count > 0;
    }, cancellationToken);

    // A prompt that never reached the hub, so nothing waits for it.
    public Task ForgetAsync(string turnId, CancellationToken cancellationToken) => ChangeAsync(prompts => prompts.Remove(turnId), cancellationToken);

    // A turn that could not be sent lets its prompt go, for when it is sent again.
    public Task GiveBackAsync(string turnId, CancellationToken cancellationToken) => SetAsync(turnId, prompt => prompt with { Claimed = false }, cancellationToken);

    public Task SeenAsync(string turnId, CancellationToken cancellationToken) => SetAsync(turnId, prompt => prompt with { Seen = true }, cancellationToken);

    public Task MadeAsync(string turnId, int chunks, int steps, CancellationToken cancellationToken) => SetAsync(turnId, prompt => prompt with { Seen = true, Chunks = chunks, Steps = steps }, cancellationToken);

    public async Task<Kept?> ReadAsync(string turnId, CancellationToken cancellationToken)
        => (await KeptList.ReadAsync<Kept>(_store, ListId, Recent, cancellationToken).ConfigureAwait(false)).GetValueOrDefault(turnId);

    // The prompt once `ready` holds of it, or null when it does not within the time.
    public async Task<Kept?> WaitAsync(string turnId, Func<Kept, bool> ready, TimeSpan longest, CancellationToken cancellationToken)
    {
        for (var waited = TimeSpan.Zero; ; waited += BetweenLooks)
        {
            if (await ReadAsync(turnId, cancellationToken).ConfigureAwait(false) is { } prompt && ready(prompt))
                return prompt;
            if (waited >= longest)
                return null;
            await _pause(BetweenLooks, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task PauseAsync(TimeSpan wait, CancellationToken cancellationToken) => _pause(wait, cancellationToken);

    private Task SetAsync(string turnId, Func<Kept, Kept> set, CancellationToken cancellationToken)
        => ChangeAsync(prompts =>
        {
            if (!prompts.TryGetValue(turnId, out var prompt))
                return false;
            prompts[turnId] = set(prompt);
            return true;
        }, cancellationToken);

    private Task ChangeAsync(Func<Dictionary<string, Kept>, bool> change, CancellationToken cancellationToken)
        => KeptList.ChangeAsync(_store, ListId, Recent, change, cancellationToken);
}
