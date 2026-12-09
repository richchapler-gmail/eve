using System;

namespace maas.Data;

// How a prompt and a memory block are put together: layout only, with no instruction.
// See eve-documentation/DECISIONS.md#decision-the-comparison-arms-score-per-turn-and-share-scaffolding.
public static class MemoryUse
{
    // The prompt comes first and the memory sits under it, so retrieval is what the answer is drawn with, not what it is about.
    // One composer serves both arms so a comparison cannot score a layout difference as retrieval. An empty block returns the prompt untouched.
    public static string Compose(string prompt, string block)
    {
        if (string.IsNullOrWhiteSpace(block))
            return prompt;

        return prompt + Environment.NewLine + Environment.NewLine + block;
    }
}
