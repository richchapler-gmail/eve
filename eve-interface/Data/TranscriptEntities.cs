using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// A noun or location as the Transcript page shows it: the words and its kind, where its vector stood only on hover, since a cache says how fast
// recall was, not whether it was right.
public sealed record EntityShown(string Kind, string Entity, string Cache, string VectorStart = "")
{
    // The pressed box's line, short enough to read down a list: "anomaly, a noun: no vector, so recall cannot find this turn by it".
    public string Line => $"{Entity}, a {Kind}: {TranscriptEntities.CacheShort(Cache)}";

    // "Vector -0.0033, -0.0253, 0.0100, ...: already in the cache", or what a missing one means.
    public string Tip => VectorStart.Length > 0
        ? TranscriptEntities.CacheMeaning(Cache) is { Length: > 0 } meaning ? $"Vector {VectorStart}: {meaning}" : $"Vector {VectorStart}"
        : TranscriptEntities.CacheMeaning(Cache);
}

// One EntityVectors row as the function app sends it to the records hub, routed there by its kind.
public sealed record EntityVectorRecord(string Entity, IReadOnlyList<double> Embedding, System.DateTimeOffset Created);

// TranscriptEntities: each turn's nouns and places as it said them, a row each; EntityVectors: each distinct text's vector once, so "England" said
// in forty turns is embedded once rather than copied with every turn.
// decision-a-turns-entities-are-embedded-as-said
public static class TranscriptEntities
{
    public const string Table = EveTables.TranscriptEntities;
    public const string VectorTable = EveTables.EntityVectors;

    public const string NounKind = "Noun";
    public const string LocationKind = "Location";

    // Where an entity's vector stood when the Transcript page read it.
    public const string Cached = "cached";
    public const string Embedded = "embedded";
    public const string Missing = "missing";

    // A turn's nouns and places as the Transcript page shows them, a pill each: nouns before places, each alphabetical.
    public static IReadOnlyList<EntityShown> ReadShown(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return (System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonArray ?? [])
                .OfType<System.Text.Json.Nodes.JsonObject>()
                .Select(item => (Entity: item["Entity"]?.ToString() ?? string.Empty, Kind: item["Kind"]?.ToString() ?? string.Empty, Cache: item["Cache"]?.ToString() ?? string.Empty,
                    VectorStart: item["VectorStart"]?.ToString() ?? string.Empty))
                .Where(item => item.Entity.Length > 0)
                .OrderBy(item => item.Kind == LocationKind ? 1 : 0).ThenBy(item => item.Entity, System.StringComparer.OrdinalIgnoreCase)
                .Select(item => new EntityShown(item.Kind == LocationKind ? "location" : "noun", item.Entity, item.Cache, item.VectorStart))
                .ToArray();
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    // The legend's words for where a vector stood, as the pressed list says them.
    public static string CacheShort(string cache) => cache switch
    {
        Cached => "vector cached",
        Embedded => "vector embedded",
        Missing => "no vector, so recall cannot find this turn by it",
        _ => cache
    };

    public static string CacheMeaning(string cache) => cache switch
    {
        Cached => "already in the cache, so nothing was embedded",
        Embedded => string.Empty,
        Missing => "no vector: its embedding never reached Data Explorer, most often because the Event Hub was throttled when the turn was sent; Logs of type transcribe for this turn say which, and recall cannot find the turn by this word until it is embedded",
        _ => cache
    };

    // A kept history's entities written again as a trial's, each id prefixed as KeptHistory.CopyCommand prefixes Transcripts'; the vectors are
    // shared by text, so nothing is embedded again.
    public static string CopyCommand(string keptUserId, string trialUserId)
        => $".set-or-append {Table} <|\n{Table}\n"
         + $"| where TranscriptId in (({EveTables.Transcripts} | where {TranscriptUser.Is(KustoText.Quote(keptUserId))} | distinct TranscriptId))\n"
         + $"| extend TranscriptId = strcat({KustoText.Quote(trialUserId + "-")}, TranscriptId)\n"
         + "| project TranscriptId, Author, Entity, Kind, Created";

    // The texts the named turns, or the named user's turns, or every turn, said that EntityVectors holds no vector for.
    public static string MissingVectorsQuery(IReadOnlyCollection<string>? turnIds, string? userId)
    {
        string where = turnIds is { Count: > 0 }
            ? $"| where TranscriptId in (dynamic([{string.Join(", ", turnIds.Distinct(System.StringComparer.Ordinal).Select(KustoText.Quote))}]))\n"
            : !string.IsNullOrWhiteSpace(userId)
                ? $"| where TranscriptId in (({EveTables.Transcripts} | where {TranscriptUser.Is(KustoText.Quote(userId))} | distinct TranscriptId))\n"
                : string.Empty;
        return $"{Table}\n{where}| distinct Entity\n"
             + $"| join kind=leftanti ({VectorTable} | distinct Entity) on Entity\n"
             + "| project Entity";
    }

    // How many of the named turns have their nouns and places in TranscriptEntities, read there and not in Transcripts, which can be ahead of it.
    // One side's alone when an author is named, since a prompt kept before its answer lands first.
    public static string LandedQuery(IReadOnlyCollection<string> turnIds, string author = "")
        => $"{Table}\n| where TranscriptId in (dynamic([{string.Join(", ", turnIds.Distinct(System.StringComparer.Ordinal).Select(KustoText.Quote))}])){(author.Length == 0 ? string.Empty : $" and Author == {KustoText.Quote(author)}")}\n"
         + "| distinct TranscriptId\n| summarize Landed = count()";

    // How many of the named turns are in Transcripts, or in PackedPrompts when it is the prompt alone that is asked about, so a turn that landed with no nouns or places is told from one that never landed.
    public static string TranscribedQuery(IReadOnlyCollection<string> turnIds, string author = "")
        => $"{(author == TranscriptLanes.UserAuthor ? EveTables.PackedPrompts : EveTables.Transcripts)}\n| where TranscriptId in (dynamic([{string.Join(", ", turnIds.Distinct(System.StringComparer.Ordinal).Select(KustoText.Quote))}]))\n"
         + "| distinct TranscriptId\n| summarize Landed = count()";

    // "european (Location, 3,072)": the entity as the turn said it, its kind and its vector's length.
    public static string Line(IEnumerable<(string Entity, string Kind, long Dimensions)> entities)
        => string.Join("; ", entities.Select(entity => $"{entity.Entity} ({entity.Kind}, {entity.Dimensions.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)})"));
}
