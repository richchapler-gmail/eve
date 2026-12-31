using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// How a Packed Prompt from before 1.2026.1226 worded a turn packed only because it led to a recalled one, so a kept run still marks it Turn Before.
// No turn is packed now. decision-recall-goes-through-nodes-to-chunks
public static class PrecedingPairs
{
    public const string ReasonStart = "it is the turn pair before ";

    public static string Reason(string followedBy) => $"{ReasonStart}{followedBy}, packed with it";

    public static bool IsPreceding(string? reason) => reason?.StartsWith(ReasonStart, StringComparison.Ordinal) == true;
}
