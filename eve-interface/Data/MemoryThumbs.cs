using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// A thumb down on a memory, pressed by the person it is of: that memory and every one on the same line that says the same are never used again, and nothing is deleted.
// Each is a row of SilverQuarantine with a reason of its own. Silver's own turning down has switches; the person's word is always in force.
public static class MemoryThumbs
{
    public const string SetFunctionName = "set_memory_thumb";
    public const string MemoryField = "memory";
    public const string TierField = "tier";
    public const string ThumbField = "thumb";
    public const string WhyField = "why";

    // How a row's reason opens; the tier follows, then what the person said of it.
    public const string Down = "turned down by hand";
    public const string Back = "let back by hand";

    // How close in meaning another memory of the same line must be to say the same: a Bronze line and the Silver made of it alone stand near 0.9, two things said in one turn well under 0.8.
    public const double SaysTheSame = 0.85;

    // A page cuts a long memory short and ends it so; it is looked up by how it begins.
    public const string CutShort = "…";

    // One memory of the line a thumb was put on: its words, what it stands on, and how close it is to the one pressed.
    public sealed record Memory(string Tier, string Chunk, IReadOnlyList<string> Keys, IReadOnlyList<string> TranscriptIds, double Score);

    private static string Own(string userId) => $"UserId == {KustoText.Quote(userId)}";

    private const string Words = @"trim(@'\s+', Chunk)";

    // Every current memory of the person as one list: Bronze with its own vector's closeness, Gold and Silver by the vector kept for their words.
    private static string Memories(string userId, string turns, string bronze, string better)
    {
        string source = $"{EveTables.Chunks} | where {Own(userId)} and Author in ('{TranscriptLanes.UserSummaryAuthor}', '{TranscriptLanes.EveSummaryAuthor}') and {turns}"
            + " | project UserId, TranscriptId, Author, Position, Chunk, Write, Embedding, Written = ingestion_time()";
        return $"let Bronze = {Chunks.LatestWrite(source)}\n"
            + $"    | summarize arg_max(Written, Chunk, Embedding) by TranscriptId, Author, Position | where {bronze}\n"
            + $"    | project Tier = '{ChunkTiers.Bronze}', Chunk, Keys = pack_array(strcat(TranscriptId, '|', Author, '|', tostring(Position))), TranscriptIds = pack_array(TranscriptId), Embedding;\n"
            + $"let Better = materialize(union ({ChunkRechunking.CurrentRows} | where {Own(userId)} and isnotempty(Chunk) | project Tier = '{ChunkTiers.Silver}', Chunk, Keys = BronzeKeys, TranscriptIds),\n"
            + $"    ({ChunkDistilling.CurrentQuery} | where {Own(userId)} | project Tier = '{ChunkTiers.Gold}', Chunk, Keys = ChunkKeys, TranscriptIds)\n"
            + $"    | where {better} | extend Entity = {MemoryVectors.Text("Chunk")});\n";
    }

    // The memories that say these very words, in the tier named or in any.
    public static string PressedQuery(string userId, string memory, string tier)
    {
        string words = memory.Trim(), says = words.EndsWith(CutShort, StringComparison.Ordinal) ? $"{Words} startswith_cs {KustoText.Quote(words[..^CutShort.Length].TrimEnd())}" : $"{Words} == {KustoText.Quote(words)}";
        return Memories(userId, says, "true", says) + "union (Bronze | project-away Embedding), (Better | project-away Entity)"
            + (tier.Length == 0 ? string.Empty : $" | where Tier == {KustoText.Quote(tier)}") + " | extend Score = 1.0";
    }

    // Every memory that stands on one of these Bronze lines, each with how close its meaning is to the words pressed.
    public static string LineQuery(string userId, string memory, IReadOnlyList<string> keys)
    {
        string list = string.Join(", ", keys.Distinct(StringComparer.Ordinal).Select(KustoText.Quote));
        string turns = string.Join(", ", keys.Select(key => key.Split('|')[0]).Distinct(StringComparer.Ordinal).Select(KustoText.Quote));
        // A Silver or Gold has its vector under its words, and a Bronze line its own.
        return $"let Pressed = coalesce(toscalar({EveTables.EntityVectors} | where Entity == {KustoText.Quote(MemoryVectors.TextOf(memory.Trim()))} | top 1 by Created desc | project Embedding),\n"
            + $"    toscalar({EveTables.Chunks} | where {Own(userId)} and TranscriptId in ({turns}) and {Words} == {KustoText.Quote(memory.Trim())} | top 1 by Created desc | project Embedding));\n"
            + Memories(userId, $"TranscriptId in ({turns})", $"strcat(TranscriptId, '|', Author, '|', tostring(Position)) in ({list})", $"array_length(set_intersect(Keys, dynamic([{list}]))) > 0")
            + "union (Bronze | extend Score = series_cosine_similarity(Embedding, Pressed)),\n"
            + $"  (Better | join kind=leftouter ({EveTables.EntityVectors} | where Entity in ((Better | project Entity)) | summarize arg_max(Created, Embedding) by Entity) on Entity | extend Score = series_cosine_similarity(Embedding, Pressed))\n"
            + "| project Tier, Chunk, Keys, TranscriptIds, Score = round(coalesce(Score, 0.0), 4)";
    }

    public static IReadOnlyList<Memory> Read(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new Memory(row.Text("Tier") ?? string.Empty, (row.Text("Chunk") ?? string.Empty).Trim(), row.Strings("Keys"), row.Strings("TranscriptIds"), row.Number("Score") ?? 0)).ToList();

    // What goes with the memories pressed: every other on their line that says the same, and the one Bronze line a memory stands on alone. A Gold made of several keeps its others.
    public static IReadOnlyList<Memory> Line(IReadOnlyList<Memory> pressed, IReadOnlyList<Memory> line)
    {
        var only = pressed.Where(memory => memory.Keys.Count == 1).Select(memory => memory.Keys[0]).ToHashSet(StringComparer.Ordinal);
        return pressed.Concat(line.Where(memory => memory.Score >= SaysTheSame || (memory.Tier == ChunkTiers.Bronze && only.Contains(memory.Keys[0]))))
            .DistinctBy(memory => (memory.Tier, memory.Chunk, memory.Tier == ChunkTiers.Bronze ? memory.Keys[0] : string.Empty)).ToList();
    }

    public static IReadOnlyList<ChunkRechunking.Quarantined> Rows(string userId, IReadOnlyList<Memory> memories, bool down, string why, DateTime made)
        => memories.Select(memory => new ChunkRechunking.Quarantined(userId, string.Empty, memory.Chunk, memory.Keys, memory.TranscriptIds,
            $"{(down ? Down : Back)}, {memory.Tier}{(why.Trim().Length == 0 ? string.Empty : $": {why.Trim()}")}", made)).ToList();

    public static string Ours => $"(Reason startswith_cs '{Down}' or Reason startswith_cs '{Back}')";

    // Every other row of the quarantine.
    public static string NotOurs => $"not{Ours}";

    // What a row is known by: the key of its Bronze line, and nothing for a Silver or Gold turned down by hand.
    public static string KeyOf => $"iff({Ours} and not(Reason startswith_cs '{Down}, {ChunkTiers.Bronze}' or Reason startswith_cs '{Back}, {ChunkTiers.Bronze}'), '', tostring(BronzeKeys[0]))";

    // Each memory's newest thumb: a Bronze line goes by its key and its words, so a line chunked again is read afresh, and a Silver or Gold by its words alone, under whatever id they are made again.
    private static string Newest(string userId, string with = "")
        => $"{EveTables.SilverQuarantine} | where {(userId.Length == 0 ? string.Empty : $"{Own(userId)} and ")}{Ours}"
            + $" | summarize arg_max(Rechunked, Reason{with}) by Key = {KeyOf}, ChunkText = Chunk | where Reason startswith_cs '{Down}'";

    // The memories left out now, by key and words, as silver's own are; the key is empty for a Silver or Gold. Everybody's where nobody is named.
    public static string InForce(string userId = "") => $"{Newest(userId)} | project Key, ChunkText";

    // What went down with the memory that says these words, by the moment it was pressed, to be let back together.
    public static string PressQuery(string userId, string memory)
    {
        string words = memory.Trim(), says = words.EndsWith(CutShort, StringComparison.Ordinal) ? $"ChunkText startswith_cs {KustoText.Quote(words[..^CutShort.Length].TrimEnd())}" : $"ChunkText == {KustoText.Quote(words)}";
        return $"let Thumbs = materialize({Newest(userId, ", BronzeKeys, TranscriptIds")});\n"
            + $"Thumbs | where Rechunked in ((Thumbs | where {says} | project Rechunked))\n"
            + $"| project Tier = extract(', ({ChunkTiers.Bronze}|{ChunkTiers.Silver}|{ChunkTiers.Gold})', 1, Reason), Chunk = ChunkText, Keys = BronzeKeys, TranscriptIds, Score = 1.0";
    }
}
