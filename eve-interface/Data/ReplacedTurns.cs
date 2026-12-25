using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// The turns whose answer was taken back: the same prompt recorded again within a minute with nearly the same answer, so the later one replaces it. Both stay
// readable; recall and Re-Chunk leave the earlier one out. decision-an-answer-taken-back-is-left-out-when-memory-is-read
public static class ReplacedTurns
{
    public const int WithinSeconds = 60;

    // Of the shorter answer's different words, the share the two must hold in common: a guess between 0, the same word said again, and 0.69, the least alike pair taken back.
    public const double SharedWords = 0.5;

    // One person's turns alone, each by the id its caller knows it by.
    public static IReadOnlySet<string> Among(IEnumerable<(string Id, DateTimeOffset? Said, string Prompt, string Response)> turns)
    {
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var same in turns.Where(turn => turn.Id.Length > 0 && turn.Said is not null && turn.Prompt.Trim().Length > 0).GroupBy(turn => turn.Prompt.Trim(), StringComparer.Ordinal))
        {
            var said = same.OrderBy(turn => turn.Said).ToList();
            for (int index = 0; index < said.Count; index++)
                if (said.Skip(index + 1).TakeWhile(later => later.Said - said[index].Said <= TimeSpan.FromSeconds(WithinSeconds))
                    .Any(later => later.Id != said[index].Id && later.Said > said[index].Said && Alike(said[index].Response, later.Response)))
                    replaced.Add(said[index].Id);
        }
        return replaced;
    }

    private static bool Alike(string first, string second)
    {
        var (one, other) = (Words(first), Words(second));
        int shorter = Math.Min(one.Count, other.Count);
        return shorter > 0 && one.Count(other.Contains) >= SharedWords * shorter;
    }

    private static HashSet<string> Words(string text)
        => System.Text.RegularExpressions.Regex.Matches(text, @"[\p{L}\p{N}]+").Select(match => match.Value.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);

    // The turns recall may pack or walk back through: a turn said after a replaced one follows whatever that one followed.
    public static IReadOnlyList<SaidTurn> Without(IReadOnlyList<SaidTurn> said, IReadOnlySet<string> replaced)
    {
        if (replaced.Count == 0)
            return said;
        var before = said.GroupBy(turn => turn.TurnId, StringComparer.Ordinal).ToDictionary(same => same.Key, same => same.First().PreviousTurnId, StringComparer.Ordinal);
        string Followed(string previous)
        {
            for (int step = 0; replaced.Contains(previous) && step < replaced.Count; step++)
                previous = before.GetValueOrDefault(previous, string.Empty);
            return replaced.Contains(previous) ? string.Empty : previous;
        }
        return said.Where(turn => !replaced.Contains(turn.TurnId)).Select(turn => turn with { PreviousTurnId = Followed(turn.PreviousTurnId) }).ToList();
    }

    // The memories that stand on a turn not replaced: a Bronze chunk on its own turn, a Silver or Gold row on any of its turns.
    public static IReadOnlyList<ChunkCandidate> Standing(IReadOnlyList<ChunkCandidate> chunks, IReadOnlySet<string> replaced)
        => replaced.Count == 0 ? chunks
            : chunks.Where(chunk => chunk.TurnIds.Count > 0 ? !chunk.TurnIds.All(replaced.Contains) : !replaced.Contains(chunk.TurnId)).ToList();
}
