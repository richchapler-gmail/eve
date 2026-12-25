using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;

namespace maas.Functions;

// Private, run by run_waiting_jobs on every tick: email_reports emails the owner each job's report filed in Logs since the last one it sent, so no job
// needs a mail tool or waits on one, and who it goes to is a deploy setting no job can name. decision-each-jobs-report-is-emailed-from-the-one-clock
public sealed class EmailReports
{
    public const string FunctionName = "email_reports";
    public const string StateId = "email-reports";

    // What Microsoft allows a sender address it provides, counted for the whole subscription:
    // https://learn.microsoft.com/azure/communication-services/concepts/service-limits
    public const int MostAMinute = 5;
    public const int MostAnHour = 10;

    // A report is looked for this far back, since a row can reach Data Explorer some minutes after the time it carries.
    public static readonly TimeSpan LooksBack = TimeSpan.FromDays(1);
    public static readonly TimeSpan Held = TimeSpan.FromMinutes(8);

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly IReadingStore _store;
    private readonly Func<string, string, string, string, CancellationToken, Task> _send;
    private readonly Action<string> _info;
    private readonly Action<string> _error;
    private readonly Func<DateTimeOffset> _now;

    // send is given an id that is the same whenever the same reports are sent, the subject, the plain words and the HTML, and throws when it is refused.
    public EmailReports(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, IReadingStore store, Func<string, string, string, string, CancellationToken, Task> send,
        Action<string> info, Action<string> error, Func<DateTimeOffset>? now = null)
    {
        _query = query;
        _store = store;
        _send = send;
        _info = info;
        _error = error;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    // Since is where it began or has told everything up to; Told are the reports after it that need no email any more; Emailed is when each was sent.
    public sealed record State
    {
        public DateTimeOffset Since { get; init; }
        public IReadOnlyDictionary<string, DateTimeOffset> Told { get; init; } = new Dictionary<string, DateTimeOffset>();
        public IReadOnlyList<DateTimeOffset> Emailed { get; init; } = [];
        public DateTimeOffset HeldUntil { get; init; }
        public int Failures { get; init; }
    }

    public async Task<JsonNode?> RunAsync(CancellationToken cancellationToken)
    {
        var now = _now();
        if (await _store.ReadAsync(StateId, cancellationToken).ConfigureAwait(false) is not { } kept)
        {
            // Begun from now, or the first tick would send him every report of the last day.
            await _store.WriteAsync(StateId, Text(new State { Since = now }), null, cancellationToken).ConfigureAwait(false);
            return null;
        }
        var state = JsonSerializer.Deserialize<State>(kept.Text) ?? new State { Since = now };
        if (state.HeldUntil > now)
            return null;

        var reports = JobReport.Read(await _query(JobReport.Query(state.Since), cancellationToken).ConfigureAwait(false)).Where(report => !state.Told.ContainsKey(report.Id)).ToList();
        if (reports.Count == 0)
            return null;
        var waiting = reports.Where(report => !report.IsNothing).ToList();
        state = Told(state, reports.Except(waiting));
        state = state with { Emailed = state.Emailed.Where(at => now - at < TimeSpan.FromHours(1)).ToList(), HeldUntil = now + Held };

        // Held before anything is sent, so two ticks never send the same one.
        if (await _store.WriteAsync(StateId, Text(state), kept.Version, cancellationToken).ConfigureAwait(false) is not { } version)
            return null;

        int room = Math.Min(MostAnHour - state.Emailed.Count, MostAMinute - state.Emailed.Count(at => now - at < TimeSpan.FromMinutes(1))), sent = 0;
        try
        {
            foreach (var together in Emails(waiting, room))
            {
                await _send(SendId(together), JobReport.Subject(together), JobReport.PlainText(together), JobReport.Html(together), cancellationToken).ConfigureAwait(false);
                sent++;
                state = Told(state, together) with { Emailed = [.. state.Emailed, now], Failures = 0 };
                version = await _store.WriteAsync(StateId, Text(state), version, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("another tick wrote what was emailed while this one held it");
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Said once and tried again every tick, since a line every five minutes would bury whatever else went wrong.
            if (state.Failures == 0)
                _error($"{FunctionName}: a report could not be emailed, and is tried again every five minutes: {ExceptionText.Of(exception)}");
            state = state with { Failures = state.Failures + 1 };
        }

        // With nothing left waiting, what is a day old need not be looked through again.
        int left = waiting.Count(report => !state.Told.ContainsKey(report.Id));
        if (left == 0 && now - LooksBack > state.Since)
            state = state with { Since = now - LooksBack, Told = state.Told.Where(told => told.Value >= now - LooksBack).ToDictionary(told => told.Key, told => told.Value) };
        await _store.WriteAsync(StateId, Text(state with { HeldUntil = now }), version, cancellationToken).ConfigureAwait(false);
        if (sent > 0)
            _info(string.Create(CultureInfo.InvariantCulture, $"{FunctionName}: {sent} sent, {left} waiting"));
        return new JsonObject { ["sent"] = sent, ["waiting"] = left };
    }

    // One email a report while the hour has room for each, else all that wait in one; none when it has no room at all.
    public static IReadOnlyList<IReadOnlyList<JobReport>> Emails(IReadOnlyList<JobReport> waiting, int room)
        => room <= 0 || waiting.Count == 0 ? [] : waiting.Count <= room ? waiting.Select(report => (IReadOnlyList<JobReport>)[report]).ToList() : [waiting];

    private static State Told(State state, IEnumerable<JobReport> reports)
    {
        var told = new Dictionary<string, DateTimeOffset>(state.Told);
        foreach (var report in reports)
            told[report.Id] = report.At;
        return state with { Told = told };
    }

    // The same reports always make the same id, by which the mail service knows a second send of one it already took.
    private static string SendId(IReadOnlyList<JobReport> reports)
        => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', reports.Select(report => report.Id)))).AsSpan(0, 16)).ToString();

    private static string Text(State state) => JsonSerializer.Serialize(state);

    // Over Azure Communication Services Email as the app's own identity, or null where the deploy gave no address to send to, as on a practice copy.
    public static Func<string, string, string, string, CancellationToken, Task>? Through(HttpClient http, TokenCredential credential, FunctionSettings settings)
        => settings is not { EmailEndpoint: { } endpoint, EmailSender: { } sender, EmailRecipient: { } recipient } ? null
            : async (id, subject, plainText, html, cancellationToken) =>
            {
                using var request = Request(endpoint, sender, recipient, id, subject, plainText, html);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (await credential.GetTokenAsync(new TokenRequestContext([Scope]), cancellationToken).ConfigureAwait(false)).Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"the mail service answered {(int)response.StatusCode}: {JsonKinds.Truncate((await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false)).Replace(recipient, "the owner", StringComparison.OrdinalIgnoreCase), 300)}");
            };

    // As Microsoft's own client sends it, Azure.Communication.Email 1.0.1.
    private const string Scope = "https://communication.azure.com//.default";

    public static HttpRequestMessage Request(string endpoint, string sender, string recipient, string id, string subject, string plainText, string html)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint}/emails:send?api-version=2023-03-31")
        {
            Content = new StringContent(new JsonObject
            {
                ["senderAddress"] = sender,
                ["recipients"] = new JsonObject { ["to"] = new JsonArray(new JsonObject { ["address"] = recipient }) },
                ["content"] = new JsonObject { ["subject"] = subject, ["plainText"] = plainText, ["html"] = html },
                ["userEngagementTrackingDisabled"] = true
            }.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Operation-Id", id);
        return request;
    }
}
