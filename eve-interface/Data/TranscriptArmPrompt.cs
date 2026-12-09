using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// What the transcript arm sends: the recalled turns as sources, the block they render to, and the prompt with the block under it.
// Shared so the desktop's comparison arm and run_turn's memory type transcript compose one prompt: eve-documentation/DECISIONS.md#decision-run-turn-is-the-shared-turn
public sealed record TranscriptArmPrompt(IReadOnlyList<TranscriptSource> Sources, string Block, string Prompt)
{
    public static TranscriptArmPrompt Compose(string personPrompt, RecallResult recall)
    {
        ArgumentNullException.ThrowIfNull(recall);

        var sources = recall.Turns
            .Select(turn => new TranscriptSource(
                turn.Timestamp,
                turn.ConversationId,
                turn.Role,
                turn.Text,
                turn.PromptInterpretationKey,
                turn.Score))
            .ToArray();

        string block = TranscriptContextBlock.Render(sources);
        return new TranscriptArmPrompt(sources, block, MemoryUse.Compose(personPrompt ?? string.Empty, block));
    }
}
