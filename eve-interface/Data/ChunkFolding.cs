using System.Globalization;

namespace maas.Data;

// Sleep's first step: the Bronze chunks written since the last fold, each turn's, folded into that person's Silver. A chunk near-identical to a
// Silver chunk of the same person and kind adds its count and turn there; the rest fold among themselves into new Silver chunks, at most
// NewPerRun a run, so a run's cost is the new chunks times that person's Silver and never the whole table again.
// eve-documentation/DECISIONS.md#decision-silver-chunks-fold-hourly-a-few-at-a-time-in-the-data-factory
public static class ChunkFolding
{
    public const string FunctionName = "fold_chunks";

    // Paused on the owner's word: a benchmark's history lands as one batch of thousands, which the fold will not split, and comparing them all ran
    // Data Explorer out of memory on every run; Deploy All leaves the hourly trigger stopped and runs no fold until the fold is redesigned.
    public static readonly bool Paused = true;

    public const double SameBar = 0.95;

    // New Silver chunks a run may make; one batch of Bronze, written together, is never split, so a run can make more when one batch holds more.
    public const int NewPerRun = 3;

    // The Bronze chunks a run reads at most, oldest first, a batch never split; new chunks are compared with each other, so a run's memory grows
    // with this squared, and the whole backlog read at once ran Data Explorer out of memory.
    public const int MostReadPerRun = 500;

    // The embedding model's leading dimensions stand for the whole vector, so near-identical is judged on these; see DECISIONS.
    public const int LinkDimensions = 256;

    // What the Data Factory's hourly run and the Fold chunks button both send: Silver replaced by Silver with this run's Bronze folded in.
    public static string Command => $".set-or-replace {EveTables.SilverChunks} <| {FunctionName}()";

    public static string FunctionCommand
        => $".create-or-alter function with (folder = \"chunks\", docstring = \"Private: SilverChunks with the Bronze chunks written since its newest Folded folded in: a chunk the same words as, or a cosine at or above {Number(SameBar)} to, a Silver chunk of its person and kind adds to its Count, LastSaid and TranscriptIds, and the rest fold among themselves into at most {NewPerRun} new Silver chunks, a batch of Bronze written together never split. Folded is the ingestion time of the newest Bronze a row has taken in, so the next run starts after it.\", skipvalidation = true) {FunctionName}() {{\n{Body}\n}}";

    private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Words(string column)
        => $"trim(@'\\s+', replace_regex(tolower({column}), @'\\s+', ' '))";

    private static string Short(string column)
        => $"array_slice({column}, 0, {(LinkDimensions - 1).ToString(CultureInfo.InvariantCulture)})";

    private static string Near(string vector, string other)
        => $"series_cosine_similarity({vector}, {other}) >= {Number(SameBar)}";

    public static string Body => string.Join("\n",
        $"let Since = coalesce(toscalar({EveTables.SilverChunks} | summarize max(Folded)), datetime(1900-01-01));",
        // How far this run reads is found on ingestion times alone, before any vector is carried.
        $"let ReadUpTo = toscalar({EveTables.Chunks} | extend Written = ingestion_time() | where Written > Since | project Written | top {MostReadPerRun} by Written asc | summarize max(Written));",
        $"let Bronze = materialize({EveTables.Chunks}",
        "| where isnotempty(Chunk) and array_length(Embedding) > 0",
        "| extend Written = ingestion_time()",
        "| where Written > Since and Written <= ReadUpTo",
        "| summarize arg_max(Written, Chunk, Kind, Embedding, Created, UserId) by TranscriptId, Author, Position",
        $"| extend Key = strcat(TranscriptId, '|', Author, '|', tostring(Position)), Words = {Words("Chunk")}, Vector = {Short("Embedding")});",
        $"let Silver = materialize({EveTables.SilverChunks}",
        "| serialize SilverRow = row_number()",
        $"| extend Words = {Words("Chunk")}, Vector = {Short("Embedding")});",
        // A Bronze chunk that matches a Silver chunk of its person and kind joins the earliest such; pairs carry the short vector only, since whole
        // vectors on every pair ran Data Explorer out of memory.
        "let Matched = Bronze",
        "| project UserId, Kind, Key, Words, Vector",
        "| join kind=inner (Silver | project UserId, Kind, SilverRow, SilverWords = Words, SilverVector = Vector) on UserId, Kind",
        $"| where Words == SilverWords or {Near("Vector", "SilverVector")}",
        "| summarize SilverRow = min(SilverRow) by Key;",
        "let Missed = materialize(Bronze | join kind=leftanti Matched on Key);",
        "let MissedShort = Missed | project UserId, Kind, Key, Words, Vector, Created;",
        "let Linked = MissedShort",
        "| join kind=inner hint.strategy=shuffle (MissedShort | project UserId, Kind, OtherKey = Key, OtherWords = Words, OtherVector = Vector, OtherCreated = Created) on UserId, Kind",
        $"| where Words == OtherWords or {Near("Vector", "OtherVector")}",
        "| summarize arg_min(OtherCreated, OtherKey) by Key",
        "| project Key, Representative = OtherKey;",
        // Each new Silver chunk is placed by its first Bronze's ingestion; the run stops after the NewPerRun-th, and nothing written later is read,
        // so Folded, the newest ingestion taken in, is a mark everything before has been folded by.
        "let Groups = Missed | join kind=inner Linked on Key | summarize FirstWritten = min(Written) by Representative;",
        $"let Cutoff = iff(toscalar(Groups | count) > {NewPerRun}, toscalar(Groups | top {NewPerRun} by FirstWritten asc | summarize max(FirstWritten)), toscalar(Bronze | summarize max(Written)));",
        "let Absorbed = Bronze",
        "| where Written <= Cutoff",
        "| join kind=inner Matched on Key",
        "| summarize arg_max(Created, Chunk, Embedding), NewCount = count(), NewIds = make_set(TranscriptId), NewFolded = max(Written) by SilverRow",
        "| project SilverRow, NewChunk = Chunk, NewEmbedding = Embedding, NewLast = Created, NewCount, NewIds, NewFolded;",
        "let Kept = Silver",
        "| join kind=leftouter Absorbed on SilverRow",
        "| extend Fresh = isnotnull(NewFolded), Newer = isnotnull(NewFolded) and NewLast > LastSaid",
        "| project UserId, Chunk = iff(Newer, NewChunk, Chunk), Kind, Embedding = iff(Newer, NewEmbedding, Embedding), Count = Count + coalesce(NewCount, tolong(0)),",
        "    FirstSaid, LastSaid = iff(Newer, NewLast, LastSaid), TranscriptIds = iff(Fresh, set_union(TranscriptIds, NewIds), TranscriptIds), Folded = iff(Fresh and NewFolded > Folded, NewFolded, Folded);",
        "let Made = Missed",
        "| where Written <= Cutoff",
        "| join kind=inner Linked on Key",
        "| summarize arg_max(Created, Chunk, Kind, Embedding), Count = count(), FirstSaid = min(Created), TranscriptIds = make_set(TranscriptId), Folded = max(Written) by UserId, Representative",
        "| project UserId, Chunk, Kind, Embedding, Count, FirstSaid, LastSaid = Created, TranscriptIds, Folded;",
        "union Kept, Made",
        "| project UserId, Chunk, Kind, Embedding, Count = tolong(Count), FirstSaid, LastSaid, TranscriptIds, Folded");
}
