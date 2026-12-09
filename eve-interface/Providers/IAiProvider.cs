using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Providers
{
    public interface IAiProvider
    {
        string? LastResponseId { get; }

        string? LastPreviousResponseId { get; }

        void ResetConversation();

        Task<string> SendPromptAsync(string prompt, TokenLedger? ledger = null);

        // Answers on a thread of the caller's choosing and records the turn there.
        // Each arm owns its thread so retrieved memory never leaks into the baseline: eve-documentation/DECISIONS.md#decision-the-raw-baseline-is-isolated-in-both-directions.
        Task<string> SendPromptAsync(ConversationThread thread, string prompt, TokenLedger? ledger = null);

        // A new, empty conversation.
        ConversationThread CreateThread();
    }


    // Stateless single-shot completion for memory helpers, deliberately not named for a provider so the seam stays provider-shaped.
    public interface ITextCompleter
    {
        string ModelId { get; }

        string TargetUri { get; }

        Task<string> CompleteAsync(string input, string callLabel, TokenLedger? ledger = null);
    }
}