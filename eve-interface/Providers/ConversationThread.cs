using System;
using System.Collections.Generic;

namespace maas.Providers
{
    // One exchange on one thread: the prompt exactly as it was sent to the model, packed when memory packed it, and the answer that came back.
    public sealed record ConversationTurn(string Prompt, string Response);

    // Whether a turn goes alone or with its thread's earlier turns: eve-documentation/DECISIONS.md#decision-a-question-reaches-eve-through-a-matrix-of-four-dimensions
    public static class ThreadModes
    {
        public const string Threaded = "Threaded";
        public const string Unthreaded = "Unthreaded";

        // The cheaper of the two, because a Threaded turn pays for every earlier turn again: eve-documentation/DECISIONS.md#decision-the-thread-is-chosen-in-the-header-and-defaults-to-unthreaded
        public const string Default = Unthreaded;

        // Google Analytics' session timeout: eve-documentation/DECISIONS.md#decision-a-thread-ends-after-an-idle-gap-that-defaults-to-thirty-minutes
        public const int DefaultIdleMinutes = 30;

        // Only the word Threaded is Threaded; anything else, nothing included, is the default.
        public static bool IsThreaded(string? mode)
            => string.Equals(mode?.Trim(), Threaded, StringComparison.OrdinalIgnoreCase);

        public static string Normalize(string? mode) => IsThreaded(mode) ? Threaded : Unthreaded;

        // What a turn sends with its prompt: the whole thread when threaded, nothing when not.
        public static IReadOnlyList<ConversationTurn> EarlierTurnsFor(string? mode, ConversationThread thread)
        {
            ArgumentNullException.ThrowIfNull(thread);
            return IsThreaded(mode) ? thread.Turns : Array.Empty<ConversationTurn>();
        }
    }

    // One conversation, owned by whoever is having it.
    // Threads are per arm because the thread records the prompt as sent: eve-documentation/DECISIONS.md#decision-the-raw-baseline-is-isolated-in-both-directions.
    public sealed class ConversationThread
    {
        private readonly List<ConversationTurn> _turns = new();

        public IReadOnlyList<ConversationTurn> Turns => _turns;

        // Held per thread rather than per provider, because on a stateful API two threads are two independent chains.
        public string? ContinuationId { get; private set; }

        // When the last turn was recorded, so an idle gap can end the thread before the next one.
        public DateTimeOffset? LastTurnAt { get; private set; }

        public void Record(string prompt, string response, string? continuationId, DateTimeOffset? at = null)
        {
            ContinuationId = continuationId ?? ContinuationId;
            LastTurnAt = at ?? LastTurnAt;
            _turns.Add(new ConversationTurn(prompt, response));
        }

        // True once the gap since the last turn has reached the idle limit; an empty thread has nothing to end.
        public bool HasIdledOut(DateTimeOffset now, TimeSpan idleLimit)
            => _turns.Count > 0 && LastTurnAt is { } last && idleLimit > TimeSpan.Zero && now - last >= idleLimit;

        public void Clear()
        {
            _turns.Clear();
            ContinuationId = null;
            LastTurnAt = null;
        }
    }
}
