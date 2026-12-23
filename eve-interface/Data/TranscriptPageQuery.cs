using System;
using System.Linq;

namespace maas.Data;

public static class TranscriptPageQuery
{
    // Each row carries its turn's timings and the answer's own Costs row, looked up for the page's rows only, after the page is cut.
    // channel is one of TurnTimingAnalysis.Channels' values; empty is every channel. userIds null is every user's turns.
    public static string Build(string table, int skip, int rowCount, string? search = null, string? channel = null, System.Collections.Generic.IReadOnlyCollection<string>? userIds = null)
    {
        string userFilter = userIds is null ? string.Empty
            : $"\n| where {TranscriptUser.IsAnyOf(string.Join(", ", userIds.Select(KustoText.Quote)))}";
        skip = Math.Max(skip, 0);
        rowCount = Math.Clamp(rowCount, 1, 100);
        string literal = KustoText.Quote(search?.Trim());
        string filter = string.IsNullOrWhiteSpace(search) ? string.Empty :
            $"\n| where Prompt contains {literal} or Response contains {literal} or TurnId contains {literal}"
            + $" or TurnId in (({EveTables.Chunks} | where Chunk contains {literal} | distinct TranscriptId))";
        string channelFilter = string.IsNullOrEmpty(channel) || !TurnTimingAnalysis.Channels.Any(choice => choice.Channel == channel)
            ? string.Empty
            : $"\n| where Channel == {KustoText.Quote(channel)}";
        return $@"let TranscriptPage = {table}
| where Role != '{TranscriptRoles.Feedback}'{userFilter}
| extend RowPrompt = iif(Role == '{TranscriptRoles.Exchange}', Prompt, '')
| extend RowResponse = iif(Role == '{TranscriptRoles.Exchange}', Response, '')
| summarize
    Timestamp = min(Timestamp),
    ConversationId = max(ConversationId),
    TurnId = max(TranscriptId),
    Prompt = max(RowPrompt),
    Response = max(RowResponse),
    PackedPrompt = max(coalesce(PackedPrompt, '')),
    PackerVersion = max(coalesce(PackerVersion, '')),
    UserDisplayName = max(tostring(Payload.UserDisplayName)),
    Pasted = max(tostring(Payload.Pasted)),
    UserId = max({TranscriptUser.Id}),
    PromptInterpretationKey = max(tostring(Payload.Interpretation.GenericInterpretation)),
    Model = max(tostring(Payload.Model)),
    Confidence = max(toint(Payload.Confidence)),
    Analyze = max(coalesce(tostring(Payload.Analyze), tostring(Payload.Dissection))),
    Channel = max(tostring(Payload.Channel)),
    AppVersion = max(tostring(Payload.AppVersion)),
    Source = max(tostring(Payload.Source)),
    PromptToAnswerMs = max(tolong(Payload.Timings.PromptToAnswerMs)),
    TimingSpans = max(iif(Role == '{TranscriptRoles.Exchange}', tostring(Payload.Timings.Spans), '')),
    BeforeTheClock = max(iif(Role == '{TranscriptRoles.Exchange}', tostring(Payload.Timings.Before), '')),
    PromptSummary = max(coalesce(PromptSummary, '')),
    ResponseSummary = max(coalesce(ResponseSummary, '')),
    PromptVector = max(array_length(PromptEmbedding)),
    ResponseVector = max(array_length(ResponseEmbedding)),
    PromptSummaryVector = max(array_length(PromptSummaryEmbedding)),
    ResponseSummaryVector = max(array_length(ResponseSummaryEmbedding)),
    PromptVectorStart = max({VectorStart("PromptEmbedding")}),
    ResponseVectorStart = max({VectorStart("ResponseEmbedding")}),
    PromptSummaryVectorStart = max({VectorStart("PromptSummaryEmbedding")}),
    ResponseSummaryVectorStart = max({VectorStart("ResponseSummaryEmbedding")}),
    SummarizedAt = min(iif(array_length(PromptSummaryEmbedding) > 0 or array_length(ResponseSummaryEmbedding) > 0, ingestion_time(), datetime(null)))
    by ExchangeId{filter}{channelFilter}
| order by Timestamp desc, ExchangeId asc
| serialize RowNumber = row_number()
| where RowNumber > {skip}
| take {rowCount + 1};
TranscriptPage
| lookup kind=leftouter ({SavedPackedPrompts}) on ExchangeId
| extend PackedPrompt = iif(isempty(PackedPrompt), coalesce(SavedPackedPrompt, ''), PackedPrompt)
| extend PackedPromptChars = strlen(PackedPrompt)
| lookup kind=leftouter ({PageChunks}) on TurnId
| extend SummarizedAt = coalesce(SummarizedAt, ChunkedAt)
| lookup kind=leftouter ({PageEntities}) on TurnId
| lookup kind=leftouter ({PageTiers}) on TurnId
| lookup kind=leftouter ({EveTables.Costs}
    | where Caller == '{CostCallers.Submit}' and isnotempty(TurnId)
    | summarize arg_max(Timestamp, InputTokens, CacheReadTokens, OutputTokens) by TurnId
    | project TurnId, InputTokens, CacheReadTokens, OutputTokens) on TurnId
| order by RowNumber asc
| project Timestamp, ConversationId, ExchangeId, TurnId, Prompt, Pasted, PackedPrompt, Response, PackerVersion, PackedPromptChars, UserDisplayName, UserId, PromptInterpretationKey, Model, Confidence, Channel, Analyze,
    AppVersion, Source, PromptToAnswerMs, TimingSpans, BeforeTheClock, InputTokens, CacheReadTokens, OutputTokens,
    PromptSummary, ResponseSummary, PromptVector, ResponseVector, PromptSummaryVector, ResponseSummaryVector,
    PromptVectorStart, ResponseVectorStart, PromptSummaryVectorStart, ResponseSummaryVectorStart, SummarizedAt, PromptChunks, ResponseChunks, TurnSummary, PackedPromptAt,
    PromptEntities, ResponseEntities, PromptTiers, ResponseTiers";
    }

    // A turn whose row has no Packed Prompt, as a claude.ai turn's never does, shows what enrich_prompt kept for the same person in the half hour
    // before it, for the same words or words the turn's prompt begins with, since a chat can record two messages as one turn; the latest wins.
    private static readonly string SavedPackedPrompts = $@"TranscriptPage
    | where isempty(PackedPrompt)
    | project ExchangeId, UserId, Prompt = trim(@'\s+', Prompt), Timestamp
    | join kind=inner ({EveTables.PackedPrompts} | project UserId, SavedPrompt = trim(@'\s+', Prompt), SavedPackedPrompt = PackedPrompt, Created) on UserId
    | where Created between ((Timestamp - 30m) .. (Timestamp + 1m)) and isnotempty(SavedPrompt) and indexof(Prompt, SavedPrompt) == 0
    | summarize arg_max(Created, SavedPackedPrompt) by ExchangeId
    | project ExchangeId, SavedPackedPrompt, PackedPromptAt = Created";

    // Each page turn's chunks, each speaker's as a list of its place, words and vector's first numbers, and the turn's summary apart; a turn
    // summarized again keeps only its last summarizing's chunks, Chunks.LatestWrite.
    private static readonly string PageChunkRows = Chunks.LatestWrite(
        "(" + EveTables.Chunks + " | where TranscriptId in ((TranscriptPage | project TurnId)) | extend Written = ingestion_time())");

    private static readonly string PageChunks = $@"{PageChunkRows}
    | summarize arg_max(Written, Chunk, Embedding, Kind) by TranscriptId, Author, Position
    | extend Item = bag_pack('Position', Position, 'Chunk', Chunk, 'Kind', Kind, 'VectorStart', {VectorStart("Embedding")})
    | summarize PromptChunks = make_list_if(Item, Author == '{TranscriptLanes.UserSummaryAuthor}'),
        ResponseChunks = make_list_if(Item, Author == '{TranscriptLanes.EveSummaryAuthor}'),
        TurnSummary = take_anyif(Chunk, Author == '{TranscriptLanes.TurnSummaryAuthor}'), ChunkedAt = max(Written) by TurnId = TranscriptId";

    // Each page turn's current Silver facts and Gold rows, on the side whose Bronze they were made from, Silver placed before Gold.
    private static readonly string PageTiers = $@"union
        ({ChunkRechunking.CurrentRows} | where isnotempty(Chunk) | project Tier = '{ChunkTiers.Silver}', Order = 0, Chunk, Kind, Keys = BronzeKeys),
        ({ChunkDistilling.CurrentQuery} | project Tier = '{ChunkTiers.Gold}', Order = 1, Chunk, Kind, Keys = ChunkKeys)
    | mv-expand Key = Keys to typeof(string)
    | extend TurnId = tostring(split(Key, '|')[0]), Author = tostring(split(Key, '|')[1])
    | where TurnId in ((TranscriptPage | project TurnId))
    | distinct TurnId, Author, Tier, Order, Chunk, Kind
    | extend Item = bag_pack('Position', Order, 'Chunk', Chunk, 'Kind', Kind, 'VectorStart', '', 'Tier', Tier)
    | summarize PromptTiers = make_list_if(Item, Author == '{TranscriptLanes.UserSummaryAuthor}'),
        ResponseTiers = make_list_if(Item, Author == '{TranscriptLanes.EveSummaryAuthor}') by TurnId";

    // Each page turn's nouns and places, the person's and eve's apart, each with where its vector stood: already in the cache before the turn,
    // made for it, or missing, as when the Event Hub refused it.
    private static readonly string PageEntities = $@"{EveTables.TranscriptEntities}
    | where TranscriptId in ((TranscriptPage | project TurnId)) and Author in ('{TranscriptLanes.UserAuthor}', '{TranscriptLanes.EveAuthor}')
    | summarize Said = min(Created) by TranscriptId, Author, Entity, Kind
    | join kind=leftouter ({EveTables.EntityVectors} | summarize arg_min(Created, Embedding) by Entity | project Entity, Vectored = Created, Embedding) on Entity
    | extend Cache = case(isnull(Vectored), '{TranscriptEntities.Missing}', Vectored < Said, '{TranscriptEntities.Cached}', '{TranscriptEntities.Embedded}')
    | extend VectorStart = iif(array_length(Embedding) > 2, strcat(round(todouble(Embedding[0]), 4), ', ', round(todouble(Embedding[1]), 4), ', ', round(todouble(Embedding[2]), 4), ', ...'), '')
    | extend Item = bag_pack('Entity', Entity, 'Kind', Kind, 'Cache', Cache, 'VectorStart', VectorStart)
    | summarize PromptEntities = make_list_if(Item, Author == '{TranscriptLanes.UserAuthor}'),
        ResponseEntities = make_list_if(Item, Author == '{TranscriptLanes.EveAuthor}') by TurnId = TranscriptId";

    // A vector's first two numbers as the Cache page shows them, empty where there is no vector.
    private static string VectorStart(string column)
        => $"iif(array_length({column}) > 1, strcat(round(todouble({column}[0]), 4), ' | ', round(todouble({column}[1]), 4)), '')";
}
