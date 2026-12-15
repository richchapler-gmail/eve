using maas.Data;
using maas.Providers;
using System.Text.RegularExpressions;

namespace maas.Tests;

// Raw is given the bare prompt and makes one stateless call, and nothing it produces re-enters the system.
// See eve-documentation/DECISIONS.md#decision-the-raw-baseline-is-isolated-in-both-directions.
public sealed class RawBaselineTests
{
    // ---- what a thread actually holds -----------------------------------------------------------

    // A thread records the prompt as sent, so a thread shared with another arm would carry retrieved memory into the baseline's history.
    [Fact]
    public void AnArmsThreadHoldsOnlyItsOwnPromptsAndAnswers()
    {
        var canonical = new ConversationThread();
        var raw = new ConversationThread();

        canonical.Record(
            "Eve's memory graph. Nodes:\n  (Sam:person)\nUser prompt:\nwhat are my children's names?",
            "Robin and Sam.",
            "id-canonical");

        raw.Record("what are my children's names?", "I don't have that information.", "id-raw");

        Assert.DoesNotContain(raw.Turns, turn => turn.Prompt.Contains("memory graph", StringComparison.Ordinal));
        Assert.DoesNotContain(raw.Turns, turn => turn.Response.Contains("Sam", StringComparison.Ordinal));

        // And Raw is still a real conversation: it remembers being asked, and what it said.
        var turn = Assert.Single(raw.Turns);
        Assert.Equal("what are my children's names?", turn.Prompt);
        Assert.Equal("I don't have that information.", turn.Response);
    }

    // A reply that carries no id must not silently detach the thread from its history.
    [Fact]
    public void AMissingResponseIdKeepsTheThreadWhereItWas()
    {
        var thread = new ConversationThread();

        thread.Record("a", "b", "id-1");
        thread.Record("c", "d", null);

        Assert.Equal("id-1", thread.ContinuationId);
        Assert.Equal(2, thread.Turns.Count);
    }

    // A cleared thread keeps neither its turns nor its continuation, so the next turn starts clean.
    [Fact]
    public void ClearingAThreadDropsBothItsTurnsAndItsContinuation()
    {
        var thread = new ConversationThread();
        thread.Record("a", "b", "id-1");

        thread.Clear();

        Assert.Empty(thread.Turns);
        Assert.Null(thread.ContinuationId);
    }
}
