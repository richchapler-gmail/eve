using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace maas.Data;

// A thumb down on a memory, pressed by the person it is of: that memory and every one on the same line that says the same are never used again, and nothing is deleted.
// Each is a row of SilverQuarantine with a reason of its own. Silver's own turning down has switches; the person's word is always in force.
public static class MemoryThumbs
{
    public const string SetFunctionName = "set_memory_thumb";
    public const string ListFunctionName = "list_memory_thumbs";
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

    // One memory of the line a thumb was put on: its words, what it stands on, how close it is to the one pressed, and when a Bronze line was written or a Silver made.
    public sealed record Memory(string Tier, string Chunk, IReadOnlyList<string> Keys, IReadOnlyList<string> TranscriptIds, double Score, DateTimeOffset? Made = null);

    private static string Own(string userId) => $"UserId == {KustoText.Quote(userId)}";

    private const string Words = @"trim(@'\s+', Chunk)";

    // Every current memory of the person as one list, each with its closeness: Bronze from the turns named, each as it was last written, and Gold and Silver. A Gold says no time:
    // it takes its keys from its Silver, so only the Silver's tells whether a key still names the line it did.
    private static string Memories(string userId, string turns, string bronze, string bronzeScore, string better)
    {
        string source = $"{EveTables.Chunks} | where {Own(userId)} and Author in ('{TranscriptLanes.UserSummaryAuthor}', '{TranscriptLanes.EveSummaryAuthor}') and {turns}"
            + $" | project UserId, TranscriptId, Author, Position, Chunk, Write, Score = {bronzeScore}, Written = ingestion_time()";
        return $"let Bronze = {Chunks.LatestWrite(source)}\n"
            + $"    | summarize arg_max(Written, Chunk, Score, Write) by TranscriptId, Author, Position | extend Key = strcat(TranscriptId, '|', Author, '|', tostring(Position)) | where {bronze}\n"
            + $"    | project Tier = '{ChunkTiers.Bronze}', Chunk, Keys = pack_array(Key), TranscriptIds = pack_array(TranscriptId), Made = iff(coalesce(Write, 0) > 0, unixtime_milliseconds_todatetime(Write), Written), Score;\n"
            + $"let Better = materialize(union ({ChunkRechunking.CurrentRows} | where {Own(userId)} and isnotempty(Chunk) | project Tier = '{ChunkTiers.Silver}', Chunk, Keys = BronzeKeys, TranscriptIds, Made = Rechunked),\n"
            + $"    ({ChunkDistilling.CurrentQuery} | where {Own(userId)} | project Tier = '{ChunkTiers.Gold}', Chunk, Keys = ChunkKeys, TranscriptIds, Made = datetime(null))\n"
            + $"    | where {better} | extend Entity = {MemoryVectors.Text("Chunk")});\n";
    }

    // The memories that say these very words, in the tier named or in any. The turns that ever held them are found first and the words looked for after, in each turn's last
    // writing alone, or a turn chunked again would give back a line it no longer has.
    public static string PressedQuery(string userId, string memory, string tier)
    {
        string words = memory.Trim(), says = words.EndsWith(CutShort, StringComparison.Ordinal) ? $"{Words} startswith_cs {KustoText.Quote(words[..^CutShort.Length].TrimEnd())}" : $"{Words} == {KustoText.Quote(words)}";
        return $"let Held = materialize({EveTables.Chunks} | where {Own(userId)} and {says} | distinct TranscriptId);\n"
            + Memories(userId, "TranscriptId in (Held)", says, "1.0", says) + "union Bronze, (Better | project-away Entity | extend Score = 1.0)"
            + (tier.Length == 0 ? string.Empty : $" | where Tier == {KustoText.Quote(tier)}");
    }

    // Every Bronze line of the turns behind these keys that one of them names or that says the same, and every Silver and Gold that stands on one of them, each with how close its
    // meaning is to the words pressed. The turn is read whole since a line may stand elsewhere in it than it did when its Silver was made.
    public static string LineQuery(string userId, string memory, IReadOnlyList<string> keys)
    {
        string list = string.Join(", ", keys.Distinct(StringComparer.Ordinal).Select(KustoText.Quote));
        string turns = string.Join(", ", keys.Select(key => key.Split('|')[0]).Distinct(StringComparer.Ordinal).Select(KustoText.Quote));
        string same = SaysTheSame.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // A Silver or Gold has its vector under its words, and a Bronze line its own.
        return $"let Pressed = coalesce(toscalar({EveTables.EntityVectors} | where Entity == {KustoText.Quote(MemoryVectors.TextOf(memory.Trim()))} | top 1 by Created desc | project Embedding),\n"
            + $"    toscalar({EveTables.Chunks} | where {Own(userId)} and TranscriptId in ({turns}) and {Words} == {KustoText.Quote(memory.Trim())} | top 1 by Created desc | project Embedding));\n"
            + Memories(userId, $"TranscriptId in ({turns})", $"Key in ({list}) or Score >= {same}", "round(coalesce(series_cosine_similarity(Embedding, Pressed), 0.0), 4)", $"array_length(set_intersect(Keys, dynamic([{list}]))) > 0")
            + "union Bronze,\n"
            + $"  (Better | join kind=leftouter ({EveTables.EntityVectors} | where Entity in ((Better | project Entity)) | summarize arg_max(Created, Embedding) by Entity) on Entity\n"
            + "  | project Tier, Chunk, Keys, TranscriptIds, Made, Score = round(coalesce(series_cosine_similarity(Embedding, Pressed), 0.0), 4))";
    }

    // What a thumb down on these words takes: the memories that say them, and what goes with those.
    public static async Task<IReadOnlyList<Memory>> FindAsync(Func<string, Task<IReadOnlyList<KustoRow>>> query, string userId, string memory, string tier)
    {
        var pressed = Read(await query(PressedQuery(userId, memory, tier)).ConfigureAwait(false));
        var keys = pressed.SelectMany(each => each.Keys).Distinct(StringComparer.Ordinal).ToList();
        return keys.Count == 0 ? pressed : Line(pressed, Read(await query(LineQuery(userId, pressed[0].Chunk, keys)).ConfigureAwait(false)));
    }

    public static IReadOnlyList<Memory> Read(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new Memory(row.Text("Tier") ?? string.Empty, (row.Text("Chunk") ?? string.Empty).Trim(), row.Strings("Keys"), row.Strings("TranscriptIds"), row.Number("Score") ?? 0, row.Time("Made"))).ToList();

    // What goes with the memories pressed: every other on their line that says the same, and the one Bronze line a Silver among them stands on alone, however it is worded. That line goes
    // only where no line of its turn says the same and it was written before the Silver was made: a turn chunked again may hold another thought there. A Gold made of several keeps its others.
    public static IReadOnlyList<Memory> Line(IReadOnlyList<Memory> pressed, IReadOnlyList<Memory> line)
    {
        var same = pressed.Concat(line.Where(memory => memory.Score >= SaysTheSame)).ToList();
        var alone = same.Where(memory => memory.Tier == ChunkTiers.Silver && memory.Keys.Count == 1).ToLookup(memory => memory.Keys[0], memory => memory.Made, StringComparer.Ordinal);
        var found = same.Where(memory => memory.Tier == ChunkTiers.Bronze).SelectMany(memory => memory.TranscriptIds).ToHashSet(StringComparer.Ordinal);
        return same.Concat(line.Where(memory => memory.Tier == ChunkTiers.Bronze && !found.Overlaps(memory.TranscriptIds) && alone[memory.Keys[0]].Any(made => memory.Made <= made)))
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

    private static string TierOfReason => $"extract(', ({ChunkTiers.Bronze}|{ChunkTiers.Silver}|{ChunkTiers.Gold})', 1, Reason)";

    // Every memory the person has turned down and not let back, the newest press first.
    public static string ListQuery(string userId)
        => $"{Newest(userId, ", BronzeKeys")} | project Tier = {TierOfReason}, Chunk = ChunkText, Keys = BronzeKeys, Reason, Pressed = Rechunked | order by Pressed desc";

    // One press: when it was, why if the person said, and what it took, the purest first. A Bronze line is known by its key too, since the same words said again later are not down.
    public sealed record Press(DateTimeOffset? At, string Why, IReadOnlyList<Memory> Memories);

    public static IReadOnlyList<Press> Presses(IReadOnlyList<KustoRow> rows)
        => rows.Zip(Read(rows), (row, memory) => (At: row.Time("Pressed"), Why: WhyOf(row.Text("Reason") ?? string.Empty), Memory: memory)).GroupBy(each => each.At)
            .Select(press => new Press(press.Key, press.Select(each => each.Why).FirstOrDefault(why => why.Length > 0) ?? string.Empty,
                press.Select(each => each.Memory).OrderBy(memory => Array.IndexOf(Purest, memory.Tier)).ToList())).OrderByDescending(press => press.At).ToList();

    private static readonly string[] Purest = [ChunkTiers.Gold, ChunkTiers.Silver, ChunkTiers.Bronze];

    // What the person said of it, after the tier; they may have typed a colon of their own.
    private static string WhyOf(string reason) => reason.IndexOf(": ", StringComparison.Ordinal) is var at and >= 0 ? reason[(at + 2)..] : string.Empty;

    // What went down with the memory that says these words, by the moment it was pressed, to be let back together.
    public static string PressQuery(string userId, string memory)
    {
        string words = memory.Trim(), says = words.EndsWith(CutShort, StringComparison.Ordinal) ? $"ChunkText startswith_cs {KustoText.Quote(words[..^CutShort.Length].TrimEnd())}" : $"ChunkText == {KustoText.Quote(words)}";
        return $"let Thumbs = materialize({Newest(userId, ", BronzeKeys, TranscriptIds")});\n"
            + $"Thumbs | where Rechunked in ((Thumbs | where {says} | project Rechunked))\n"
            + $"| project Tier = {TierOfReason}, Chunk = ChunkText, Keys = BronzeKeys, TranscriptIds, Score = 1.0";
    }
}
