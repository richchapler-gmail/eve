using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// How Enrich words a turn it packed only because it leads to a recalled one, so Conversation can mark it TURN BEFORE, and the query both Enrich and
// RankTurns walk back with.
public static class PrecedingPairs
{
    public const string ReasonStart = "it is the turn pair before ";

    public static string Reason(string followedBy) => $"{ReasonStart}{followedBy}, packed with it";

    public static bool IsPreceding(string? reason) => reason?.StartsWith(ReasonStart, StringComparison.Ordinal) == true;
}
