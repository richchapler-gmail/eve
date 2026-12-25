using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Private, run by run_waiting_jobs: start_work starts at most one developer and one peer review a tick, each a run of a task on Claude that has no schedule
// of its own. No model is asked here, and with no task's token in the vault it ends before it reads anything else.
// decision-the-clock-starts-a-developer-only-on-what-is-marked-ready
public sealed class StartWork
{
    public const string FunctionName = "start_work";
    public const string KeptAs = "work-starts";

    // Longer than a tick and shorter than any work: a start whose claim is not on the queue yet still counts this long.
    public static readonly TimeSpan Settles = TimeSpan.FromMinutes(15);
    // A task that refused a start is left alone this long, so one that is paused or over its hour is asked twice an hour and not twelve times.
    public static readonly TimeSpan Rests = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    // Claude's own start address and token, wherever they stand in what was pasted. The host is fixed here, so a token is never sent to another.
    private static readonly Regex Address = new(@"https://api\.anthropic\.com/v1/claude_code/routines/(?<id>trig_[A-Za-z0-9]+)/fire(?![A-Za-z0-9/])", RegexOptions.CultureInvariant);
    private static readonly Regex Token = new("sk-ant-oat01-[A-Za-z0-9_-]+", RegexOptions.CultureInvariant);
    private static readonly Regex SessionName = new("^[A-Za-z0-9_-]{1,80}$", RegexOptions.CultureInvariant);
    private static readonly Regex ErrorKind = new("^[a-z_]{1,40}$", RegexOptions.CultureInvariant);

    private readonly Func<string, CancellationToken, Task<string?>> _secret;
    private readonly string? _instance;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<JsonObject, CancellationToken, Task<JsonNode?>> _setItem;
    private readonly IReadingStore _store;
    private readonly HttpClient _http;
    private readonly Action<string> _info;
    private readonly Action<string> _error;
    private readonly Func<DateTimeOffset> _now;

    // secret answers null for a name the vault does not hold; instance is what every one of its names begins with.
    public StartWork(Func<string, CancellationToken, Task<string?>> secret, string? instance, Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query,
        Func<JsonObject, CancellationToken, Task<JsonNode?>> setItem, IReadingStore store, HttpClient http, Action<string> info, Action<string> error, Func<DateTimeOffset>? now = null)
    {
        _secret = secret;
        _instance = instance;
        _query = query;
        _setItem = setItem;
        _store = store;
        _http = http;
        _info = info;
        _error = error;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public sealed record Started(string ItemId, string Name, DateTimeOffset At);

    // What is kept between ticks: the starts of the last minutes, the changes a peer review was given, and until when a task that refused is left alone.
    public sealed record Kept
    {
        public IReadOnlyList<Started> Recent { get; init; } = [];
        public IReadOnlyList<string> Given { get; init; } = [];
        public IReadOnlyDictionary<string, DateTimeOffset> Resting { get; init; } = new Dictionary<string, DateTimeOffset>();
    }

    public static string SecretName(string instance, string task) => $"{instance}-start-{task.ToLowerInvariant()}";

    // Both halves, or null when either is missing or there are two of one, which would send one task's token to another's address.
    public static (string Address, string Token)? ReadStart(string? pasted)
        => pasted is not null && Address.Matches(pasted).Select(match => match.Value).Distinct().ToList() is [var address]
            && Token.Matches(pasted).Select(match => match.Value).Distinct().ToList() is [var token] ? (address, token) : null;

    public async Task<JsonNode?> RunAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(_instance))
            return Said("this instance has no name, so its tasks cannot be found");
        // Read each tick and never kept, so a token taken out of the vault stops the next start.
        var starts = new Dictionary<string, (string Address, string Token)>(StringComparer.Ordinal);
        foreach (string task in ReadyWork.Tasks)
        {
            string? pasted = await _secret(SecretName(_instance, task), cancellationToken).ConfigureAwait(false);
            if (ReadStart(pasted) is { } start)
                starts[task] = start;
            else if (!string.IsNullOrWhiteSpace(pasted))
                _error($"{FunctionName}: {SecretName(_instance, task)} does not hold one start address and one token, so nothing starts on it");
        }
        if (starts.Count == 0)
            return Said("no task can be started yet: the vault holds no start address and token");

        var reads = await Task.WhenAll(_query(QueueTable.LatestQuery(null, null, null), cancellationToken), _query(Bottlenecks.ChangesQuery(), cancellationToken)).ConfigureAwait(false);
        var latest = QueueTable.Read(reads[0]);
        var changes = Bottlenecks.ReadChanges(reads[1]);
        DateTimeOffset now = _now();
        var stored = await _store.ReadAsync(KeptAs, cancellationToken).ConfigureAwait(false);
        string? version = stored?.Version;
        var before = stored is null ? new Kept() : JsonSerializer.Deserialize<Kept>(stored.Value.Text) ?? new Kept();
        var open = changes.Select(ReadyWork.Named).ToHashSet(StringComparer.Ordinal);
        var kept = new Kept
        {
            Recent = before.Recent.Where(start => now - start.At < Settles).ToList(),
            // With no list of open changes to go by, none is forgotten, or each would be read again.
            Given = changes.Count == 0 ? before.Given : before.Given.Where(open.Contains).ToList(),
            Resting = before.Resting.Where(task => task.Value > now).ToDictionary(task => task.Key, task => task.Value, StringComparer.Ordinal),
        };

        var answer = new JsonObject();
        var able = starts.Keys.Where(task => !kept.Resting.ContainsKey(task)).ToHashSet(StringComparer.Ordinal);
        var recent = kept.Recent.SelectMany(start => new[] { start.ItemId, start.Name }).ToHashSet(StringComparer.Ordinal);
        var (developer, why) = ReadyWork.Developer(latest, changes, recent, able, now);
        answer["developer"] = developer is null ? why : $"{developer.Name} on {developer.ItemId}";
        var review = able.Contains(ReadyWork.PeerReview) ? ReadyWork.Review(changes, kept.Given, now) : null;
        answer["review"] = review is null ? "nothing to start" : review.Key;

        foreach (var start in new[] { developer, review }.OfType<WorkStart>())
        {
            var was = kept;
            kept = kept with
            {
                Recent = start.ItemId.Length == 0 ? kept.Recent : [.. kept.Recent, new Started(start.ItemId, start.Name, now)],
                Given = [.. kept.Given, .. start.Changes],
            };
            // Kept before the start is asked for, so of two ticks at once one starts it.
            if (await _store.WriteAsync(KeptAs, JsonSerializer.Serialize(kept), version, cancellationToken).ConfigureAwait(false) is not { } written)
                return Said("another tick is starting work");
            version = written;

            var (session, refusal, mayHaveStarted) = await FireAsync(starts[start.Task], start.Words, cancellationToken).ConfigureAwait(false);
            if (refusal is not null)
            {
                _error($"{FunctionName}: the {start.Task} task did not start for {start.Key}: {refusal}");
                answer["failure"] = refusal;
                // One that may have started all the same stays counted, since a second start would put two at one item.
                kept = (mayHaveStarted ? kept : was) with { Resting = new Dictionary<string, DateTimeOffset>(was.Resting, StringComparer.Ordinal) { [start.Task] = now + Rests } };
                version = await _store.WriteAsync(KeptAs, JsonSerializer.Serialize(kept), version, cancellationToken).ConfigureAwait(false);
                if (version is null)
                    return answer;
                continue;
            }
            _info($"{FunctionName}: started {(start.Name.Length > 0 ? $"{start.Name} on {start.ItemId}" : $"a peer review of {start.Key}")}, {start.Task}, session {session}");
            if (start.ItemId.Length > 0)
                await ClaimAsync(start, session, now, cancellationToken).ConfigureAwait(false);
        }
        return answer;
    }

    // The claim is written for the run, since it reads for minutes before it could write its own; it carries the name the run goes by, so its own notes pass,
    // and the model and session, so what a start used can be told by item.
    private async Task ClaimAsync(WorkStart start, string session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var saved = await _setItem(new JsonObject
        {
            ["itemId"] = start.ItemId,
            ["progress"] = $"Building: just started. {start.Name}",
            ["addComment"] = $"{start.Name}: {ReadyWork.StartedByTheClock}{start.Task}, {now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)}, session {session}.",
            [NameAskingUser.UserIdField] = FunctionName,
        }, cancellationToken).ConfigureAwait(false);
        if (!JsonKinds.IsTruthy(saved?["saved"]))
            _error($"{FunctionName}: {start.Name} was started on {start.ItemId}, and its claim could not be written: {JsonKinds.StringOrNull(saved?["message"])}");
    }

    // Asked once and never again here: Claude keeps no key to tell a second ask from the first. The token is in the header alone, and what is said of a
    // failure is its number and kind, never the answer's own words.
    private async Task<(string Session, string? Refusal, bool MayHaveStarted)> FireAsync((string Address, string Token) start, string words, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, start.Address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", start.Token);
        request.Headers.Add("anthropic-version", "2023-06-01");
        request.Content = new StringContent(new JsonObject { ["text"] = words }.ToJsonString(), Encoding.UTF8, "application/json");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        try
        {
            using var response = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            JsonNode? said = null;
            try { said = JsonNode.Parse(await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false)); }
            catch (JsonException) { }
            if (response.IsSuccessStatusCode)
                return (Only(SessionName, (said as JsonObject)?["claude_code_session_id"]) ?? "not named", null, true);
            string kind = Only(ErrorKind, ((said as JsonObject)?["error"] as JsonObject)?["type"]) ?? "no reason given";
            return ("", string.Create(CultureInfo.InvariantCulture, $"Claude answered {(int)response.StatusCode}, {kind}"), (int)response.StatusCode >= 500);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return ("", $"Claude did not answer: {exception.GetType().Name}", true);
        }
    }

    private static string? Only(Regex form, JsonNode? value) => JsonKinds.StringOrNull(value) is { } text && form.IsMatch(text) ? text : null;

    private static JsonObject Said(string why) => new() { ["developer"] = why };
}
