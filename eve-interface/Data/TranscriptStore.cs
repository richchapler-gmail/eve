using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Azure;

namespace maas.Data;

// Read path for transcripts. Writes go through the records Event Hub; this only queries the
// Kusto database Azure Data Explorer ingests them into.
public sealed class TranscriptStore
{

    // The page-size ceiling the tab's selector is bounded by. Rendering is a flat ListView with
    // no virtualization budget worth the name, and a page is something a person reads.
    public const int MaxPageSize = 100;

    private static readonly HttpClient _httpClient = new();

    private readonly Uri _queryEndpoint;
    private readonly string _databaseName;
    private readonly string _tableName;
    private readonly TokenCredential _credential;

    public TranscriptStore(string queryUri, string databaseName, string tableName, TokenCredential credential)
    {
        var baseUri = new Uri(queryUri.TrimEnd('/') + "/");
        _queryEndpoint = new Uri(baseUri, "v2/rest/query");
        _databaseName = databaseName;
        _tableName = tableName;

        // Wrapped here so this class, not its caller, owns the token-fetch cost; see CachingTokenCredential.
        _credential = CachingTokenCredential.Wrap(credential);
    }

    // Splits each exchange row into a user turn and an assistant turn, so recall can weigh what the user said above what Eve said.
    // Feedback rows drop out because they yield no text.
    private const string NormalizeToTurns = @"
| mv-expand Part = dynamic(['User', 'Assistant']) to typeof(string)
| extend Text = case(
    Role == 'Exchange' and Part == 'User', Prompt,
    Role == 'Exchange', Response,
    '')
| extend Role = iif(Role == 'Exchange', Part, Role)
| where isnotempty(Text)
| project-away Part";

    public async Task<RecallResult> RecallTurnsAsync(IEnumerable<string> cues, string currentConversationId, string userId, int maxResults = 5, CancellationToken cancellationToken = default)
    {
        var terms = cues
            .Where(cue => !string.IsNullOrWhiteSpace(cue))
            .Select(cue => cue.Trim())
            .Where(cue => cue.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToArray();

        if (terms.Length == 0)
            return new RecallResult([], RecallEvidence.Skipped([], "no usable cues after filtering"));

        maxResults = Math.Clamp(maxResults, 1, 20);
        string scoreExpression = string.Join(" + ", terms.Select(BuildRecallScoreExpression));
        string conversation = KustoText.Quote(currentConversationId);
        string user = KustoText.Quote(userId);

        // Each turn is distinct evidence, so no dedup: a fact stated three times returns
        // three rows. A user stating something outranks Eve repeating it.
        string csl = $@"{_tableName}
| where ConversationId != {conversation}
| where {TranscriptUser.Is(user)}{NormalizeToTurns}
| extend Score = ({scoreExpression}) * iif(Role == 'User', 2.0, 1.0)
| where Score > 0
| sort by Score desc, Timestamp desc
| take {maxResults}
| project Timestamp, ConversationId, ExchangeId, TurnId = TranscriptId, Role, Text, Score, UserDisplayName=tostring(Payload.UserDisplayName), PromptInterpretationKey=tostring(Payload.Interpretation.GenericInterpretation)";

        string responseText = await ExecuteQueryAsync(csl, cancellationToken);
        var turns = ParseRecalledTurns(responseText);

        var evidence = new RecallEvidence(
            terms,
            csl,
            turns.Count,
            turns.Select(turn => new RecallSource(turn.ConversationId, turn.TurnId, turn.Role, turn.Score)).ToArray());

        return new RecallResult(turns, evidence);
    }

    public async Task<IReadOnlyList<TranscriptItem>> QueryTranscriptAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        string conversation = KustoText.Quote(conversationId);
        string csl = $@"{_tableName}
| where ConversationId == {conversation}{NormalizeToTurns}
| extend RoleRank = iif(Role == 'Assistant', 1, 0)
| order by Timestamp asc, ExchangeId asc, RoleRank asc
| project Timestamp, ConversationId, ExchangeId, TurnId = TranscriptId, Role, Text, UserDisplayName=tostring(Payload.UserDisplayName), PromptInterpretationKey=tostring(Payload.Interpretation.GenericInterpretation), Model=tostring(Payload.Model)";

        string responseText = await ExecuteQueryAsync(csl, cancellationToken);
        return ParseTranscripts(responseText);
    }

    // One row per exchange, grouped by ExchangeId so a stray duplicate row still shows once.
    // Paging uses row_number() plus one extra row because Kusto has no OFFSET and HasMore must be answered without a count query.
    public string BuildTurnPageQuery(int skip, int rowCount, string? search = null, string? channel = null, IReadOnlyCollection<string>? userIds = null)
        => TranscriptPageQuery.Build(_tableName, skip, rowCount, search, channel, userIds);

    public async Task<TranscriptExchangePage> QueryTurnPageAsync(int skip, int rowCount, CancellationToken cancellationToken = default, string? search = null, string? channel = null, IReadOnlyCollection<string>? userIds = null)
    {
        skip = Math.Max(skip, 0);
        rowCount = Math.Clamp(rowCount, 1, MaxPageSize);

        string csl = BuildTurnPageQuery(skip, rowCount, search, channel, userIds);

        string responseText = await ExecuteQueryAsync(csl, cancellationToken);
        var fetched = ParseExchanges(responseText);

        bool hasMore = fetched.Count > rowCount;
        var items = hasMore ? fetched.Take(rowCount).ToArray() : fetched;
        return new TranscriptExchangePage(items, skip, hasMore);
    }

    public string BuildQueryRequestBody(string query)
        => JsonSerializer.Serialize(new { db = _databaseName, csl = query });

    private async Task<string> ExecuteQueryAsync(string query, CancellationToken cancellationToken)
    {
        string requestJson = BuildQueryRequestBody(query);

        using var response = await SendKustoRequestAsync(_queryEndpoint, requestJson, cancellationToken);
        string responseText = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Data Explorer chat history query failed: {(int)response.StatusCode} {response.ReasonPhrase}. {responseText}");

        return responseText;
    }

    private Task<HttpResponseMessage> SendKustoRequestAsync(Uri endpoint, string requestJson, CancellationToken cancellationToken)
        => KustoRequest.SendAsync(_httpClient, _credential, endpoint, requestJson, cancellationToken);

    private static IReadOnlyList<RecalledTurn> ParseRecalledTurns(string responseText)
    {
        var turns = new List<RecalledTurn>();
        foreach (var row in KustoTable.Read(responseText))
        {
            turns.Add(new RecalledTurn(
                row.Time("Timestamp") ?? DateTimeOffset.MinValue,
                row.Text("ConversationId") ?? string.Empty,
                row.Text("ExchangeId") ?? string.Empty,
                row.Text("TurnId") ?? string.Empty,
                row.Text("Role") ?? string.Empty,
                row.Text("Text") ?? string.Empty,
                row.Text("UserDisplayName") ?? string.Empty,
                row.Text("PromptInterpretationKey") ?? string.Empty,
                row.Number("Score") ?? 0));
        }

        return turns;
    }

    private static long? WholeOrNull(double? value) => value is { } number ? (long)Math.Round(number) : null;

    internal static IReadOnlyList<TranscriptExchange> ParseExchanges(string responseText)
    {
        var exchanges = new List<TranscriptExchange>();
        foreach (var row in KustoTable.Read(responseText))
        {
            exchanges.Add(new TranscriptExchange(
                row.Time("Timestamp") ?? DateTimeOffset.MinValue,
                row.Text("ConversationId") ?? string.Empty,
                row.Text("ExchangeId") ?? string.Empty,
                row.Text("TurnId") ?? string.Empty,
                row.Text("Prompt") ?? string.Empty,
                row.Text("PackedPrompt") ?? string.Empty,
                row.Text("Response") ?? string.Empty,
                row.Text("PackerVersion") ?? string.Empty,
                (int)(row.Number("PackedPromptChars") ?? 0),
                row.Text("UserDisplayName") ?? string.Empty,
                row.Text("PromptInterpretationKey") ?? string.Empty,
                row.Text("Model") ?? string.Empty,
                row.Text("Channel") ?? string.Empty,
                row.Text("Analyze") ?? string.Empty)
            {
                AppVersion = row.Text("AppVersion") ?? string.Empty,
                Source = row.Text("Source") ?? string.Empty,
                UserId = row.Text("UserId") ?? string.Empty,
                SummarizedAt = row.Time("SummarizedAt"),
                PackedPromptAt = row.Time("PackedPromptAt"),
                Pasted = row.Text("Pasted") ?? string.Empty,
                PromptChunks = Chunks.Read(row.Raw("PromptChunks")),
                TurnSummary = row.Text("TurnSummary") ?? string.Empty,
                ResponseChunks = Chunks.Read(row.Raw("ResponseChunks")),
                PromptEntities = TranscriptEntities.ReadShown(row.Raw("PromptEntities")),
                ResponseEntities = TranscriptEntities.ReadShown(row.Raw("ResponseEntities")),
                PromptSummary = row.Text("PromptSummary") ?? string.Empty,
                ResponseSummary = row.Text("ResponseSummary") ?? string.Empty,
                Vectors = new TranscriptVectors(WholeOrNull(row.Number("PromptVector")), WholeOrNull(row.Number("ResponseVector")),
                    WholeOrNull(row.Number("PromptSummaryVector")), WholeOrNull(row.Number("ResponseSummaryVector")))
                {
                    PromptStart = row.Text("PromptVectorStart") ?? string.Empty,
                    ResponseStart = row.Text("ResponseVectorStart") ?? string.Empty,
                    PromptSummaryStart = row.Text("PromptSummaryVectorStart") ?? string.Empty,
                    ResponseSummaryStart = row.Text("ResponseSummaryVectorStart") ?? string.Empty,
                },
                // A turn through MCP carries no timings of its own, so its bar is enrich_prompt's, read from the Packed Prompt it kept.
                Timing = new RecordedTurnTiming(
                    WholeOrNull(row.Number("PromptToAnswerMs")),
                    TurnTimingAnalysis.ReadSpans(row.Text("TimingSpans")) is { Count: > 0 } spans ? spans : TurnTimingAnalysis.FromEnrichSteps(row.Text("PackedPrompt")))
                {
                    Response = row.Text("Response") ?? string.Empty,
                    Before = TurnTimingAnalysis.ReadBefore(row.Text("BeforeTheClock")),
                    InputTokens = WholeOrNull(row.Number("InputTokens")),
                    CacheReadTokens = WholeOrNull(row.Number("CacheReadTokens")),
                    OutputTokens = WholeOrNull(row.Number("OutputTokens"))
                }
            });
        }

        return exchanges;
    }

    private static IReadOnlyList<TranscriptItem> ParseTranscripts(string responseText)
    {
        var transcripts = new List<TranscriptItem>();
        foreach (var row in KustoTable.Read(responseText))
        {
            transcripts.Add(new TranscriptItem(
                row.Time("Timestamp") ?? DateTimeOffset.MinValue,
                row.Text("ConversationId") ?? string.Empty,
                row.Text("ExchangeId") ?? string.Empty,
                row.Text("TurnId") ?? string.Empty,
                row.Text("Role") ?? string.Empty,
                row.Text("Text") ?? string.Empty,
                row.Text("UserDisplayName") ?? string.Empty,
                row.Text("PromptInterpretationKey") ?? string.Empty,
                row.Text("Model") ?? string.Empty));
        }

        return transcripts;
    }

    private static string BuildRecallScoreExpression(string term)
    {
        string quoted = KustoText.Quote(term);
        return $"iif(tostring(Payload.Interpretation.GenericInterpretation) contains {quoted}, 5, 0) + iif(Text contains {quoted}, 3, 0)";
    }
}

// One exchange: prompt, packed prompt and response, with PackedPromptChars carried so the tab shows what the table holds.
// The size stays visible because unbounded packed prompts are a defect worth seeing on the same screen.
public sealed record TranscriptExchange(
    DateTimeOffset Timestamp,
    string ConversationId,
    string ExchangeId,
    string TurnId,
    string Prompt,
    string PackedPrompt,
    string Response,
    string PackerVersion,
    int PackedPromptChars,
    string UserDisplayName,
    string PromptInterpretationKey,
    string Model,
    // Which channel the turn came in on, shown on the row because a phone turn and a typed turn read alike otherwise.
    string Channel = "",
    // The packed Analyze summary the turn recorded, empty on every turn written before it existed.
    string Analyze = "")
{
    // The build that recorded the turn, and where its time went; an older turn has no timings and reads as none.
    public string AppVersion { get; init; } = string.Empty;

    // What the turn came from, as it identified itself: the computer's name or the calling phone's number; empty before v7 of the record shape.
    public string Source { get; init; } = string.Empty;

    public RecordedTurnTiming Timing { get; init; } = new(null, []);

    // Each speaker's chunks as embed_turn's model boiled them down, empty until it has, and which of the four texts have a vector.
    public string PromptSummary { get; init; } = string.Empty;
    public string ResponseSummary { get; init; } = string.Empty;
    // Whose turn it is, so a turn sent again to embed_turn is recorded as that person's, not as whoever pressed Summarize.
    public string UserId { get; init; } = string.Empty;
    // When the row holding a summary's vector landed, so how long summarizing takes is measured from the turns themselves.
    public DateTimeOffset? SummarizedAt { get; init; }

    // What was pasted or attached with the prompt, as send_event was given it; empty when nothing was.
    public string Pasted { get; init; } = string.Empty;

    // When enrich_prompt kept the turn's Packed Prompt, the end of its real time; null for a turn whose Packed Prompt is on its own row.
    public DateTimeOffset? PackedPromptAt { get; init; }

    // Each speaker's summary a chunk a row, from Chunks; none for a turn summarized before the table, which shows its one-line summary.
    public IReadOnlyList<ChunkShown> PromptChunks { get; init; } = [];

    // The whole turn restated in one line, "Asked: … Answered: …"; empty for a turn from before summaries.
    public string TurnSummary { get; init; } = string.Empty;
    public IReadOnlyList<ChunkShown> ResponseChunks { get; init; } = [];

    // Each side's nouns and places from TranscriptEntities, with whether each one's vector was cached, embedded for the turn, or missing.
    public IReadOnlyList<EntityShown> PromptEntities { get; init; } = [];
    public IReadOnlyList<EntityShown> ResponseEntities { get; init; } = [];

    // A turn this young with no summary is still being summarized; one older was never sent, or failed.
    public static readonly TimeSpan StillSummarizing = TimeSpan.FromMinutes(5);

    // How long summarizing took on the turns at hand, the median, so the expectation comes from what eve has been doing and not from a guess;
    // a turn summarized long after it was recorded was sent again by Summarize and would skew it, so it is left out.
    public static TimeSpan? UsualSummarizing(IEnumerable<TranscriptExchange> exchanges)
    {
        var took = exchanges.Where(turn => turn.SummarizedAt is not null)
            .Select(turn => turn.SummarizedAt!.Value - turn.Timestamp)
            .Where(span => span > TimeSpan.Zero && span < StillSummarizing)
            .OrderBy(span => span).ToArray();
        return took.Length == 0 ? null : took[took.Length / 2];
    }
    public TranscriptVectors Vectors { get; init; } = new(null, null, null, null);
}

// How long each of a turn's four vectors is, null where none has been made yet, and each one's first numbers as the page shows them.
public sealed record TranscriptVectors(long? Prompt, long? Response, long? PromptSummary, long? ResponseSummary)
{
    public string PromptStart { get; init; } = string.Empty;
    public string ResponseStart { get; init; } = string.Empty;
    public string PromptSummaryStart { get; init; } = string.Empty;
    public string ResponseSummaryStart { get; init; } = string.Empty;

    // Each text's vector cell beside it, "-0.0422 | -0.0076 …" once made, so what has been vectorized and what has not reads at once.
    public string PromptCell => Cell(Prompt, PromptStart, Pending);
    public string ResponseCell => Cell(Response, ResponseStart, Pending);
    public string PromptSummaryCell => Cell(PromptSummary, PromptSummaryStart, SummaryMissing);
    public string ResponseSummaryCell => Cell(ResponseSummary, ResponseSummaryStart, SummaryMissing);

    private static string Cell(long? length, string start, string missing)
        => length is > 0 ? (start.Length > 0 ? start + " …" : $"{length.Value:N0} numbers") : missing;

    public const string Pending = "pending";
    // A side summarized and found to hold nothing worth keeping.
    public const string NoFacts = "no meaningful chunks";

    // Summarizing ran once either summary has a vector, so a summary still missing is one the model found nothing to keep in, not one waiting.
    public bool Summarized => PromptSummary is > 0 || ResponseSummary is > 0;

    private string SummaryMissing => Summarized ? NoFacts : Pending;
}

// HasMore is answered by the query rather than guessed from Items.Count, so a page that
// happens to be exactly full does not offer a Next that lands on nothing.
public sealed record TranscriptExchangePage(
    IReadOnlyList<TranscriptExchange> Items,
    int Skip,
    bool HasMore);

public sealed record TranscriptItem(
    DateTimeOffset Timestamp,
    string ConversationId,
    string ExchangeId,
    string TurnId,
    string Role,
    string Text,
    string UserDisplayName,
    string PromptInterpretationKey,
    string Model);
