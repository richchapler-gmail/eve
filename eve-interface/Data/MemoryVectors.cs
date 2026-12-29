using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// The vector of each Silver and Gold memory, kept in EntityVectors by the memory's words, so a memory of any tier can be found by its meaning.
// decision-one-embedding-cache-for-every-text, decision-memories-are-matched-by-cosine-similarity-alone
public static class MemoryVectors
{
    // How many a refine_chunks run gives vectors: an answer's memory search shares the embedding allowance, and every turn shares the Event Hub's.
    public const int MostPerRun = 1000;

    // The hub takes 1 MB a second and a vector is about 10 KB, so a piece this size each PieceEvery leaves half of it to the turns.
    public const int TextsPerPiece = 50;
    public static readonly TimeSpan PieceEvery = TimeSpan.FromSeconds(1);

    // The words a memory's vector is made from: what eve said without "Eve says", an opening all of hers share. decision-eves-side-is-said-by-eve
    public static string Text(string chunk) => $"trim(@'\\s+', replace_regex({chunk}, @'(?i)^(the answer|eve) (says|said)( that)?,?\\s+', ''))";

    // The same words of one memory about to be written, so its vector stands under the name a search looks it up by.
    public static string TextOf(string chunk)
        => System.Text.RegularExpressions.Regex.Replace(chunk, @"^(the answer|eve) (says|said)( that)?,?\s+", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant).Trim();

    // The words of every current Silver and Gold memory, and when each was made.
    public static string TextsQuery
        => $"union ({ChunkRechunking.CurrentRows} | project UserId, Chunk, Made = Rechunked), ({ChunkDistilling.CurrentQuery} | project UserId, Chunk, Made = Distilled)"
            + $" | project UserId, Made, Entity = {Text("Chunk")} | where isnotempty(Entity)";

    // The newest of them that have no vector, with how many there are; a trial's made-up people are left out, as refine_chunks leaves them.
    public static string MissingQuery
        => string.Join("\n",
            $"let Missing = materialize({TextsQuery}",
            $"| where UserId !startswith '{TrialRequests.TrialIdPrefix}' | summarize Made = max(Made) by Entity",
            $"| join kind=leftanti ({EveTables.EntityVectors} | distinct Entity) on Entity);",
            $"Missing | top {MostPerRun.ToString(CultureInfo.InvariantCulture)} by Made desc | project Entity, Waiting = toscalar(Missing | count)");

    // A vector to five places, as recall compares it, which halves what the hub carries.
    public static EntityVectorRecord Record(string text, IReadOnlyList<double> vector, DateTimeOffset made)
        => new(text, vector.Select(value => Math.Round(value, RecallQueries.VectorPlaces)).ToArray(), made);
}
