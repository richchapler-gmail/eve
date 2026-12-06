using eve.Data;
using Xunit;

namespace eve.Tests;

// The Instructions tab's table: a new instruction is named from its words, and only what is in force is read back.
public sealed class InstructionsTabTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);

    // A new instruction's id is readable, its first words and the moment it was written, so two written alike never collide.
    [Theory]
    [InlineData("End the answer once it is answered.", "end-the-answer-once-20261024120000")] // its first four words, then the moment it was written
    [InlineData("!!! ???", "instruction-20261024120000")]                                     // words with nothing to name it by
    public void ANewInstructionIsNamedFromItsWords(string text, string id)
        => Assert.Equal(id, InstructionTable.NewId(text, Now));

    // A retired version and an empty one are not in force, so the tab and the packing never see them.
    [Fact]
    public void OnlyTheInstructionsInForceAreRead()
    {
        string frames = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["FrameType"] = "DataSetHeader" },
            new System.Text.Json.Nodes.JsonObject
            {
                ["FrameType"] = "DataTable",
                ["TableKind"] = "PrimaryResult",
                ["Columns"] = new System.Text.Json.Nodes.JsonArray(new[] { "Id", "Version", "SavedAt", "SavedBy", "Text", "Retired" }
                    .Select(name => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject { ["ColumnName"] = name }).ToArray()),
                ["Rows"] = new System.Text.Json.Nodes.JsonArray(
                    new System.Text.Json.Nodes.JsonArray("no-closing-question", 1, "2026-10-24T00:00:00Z", "seed", "Do not close with a question.", false),
                    new System.Text.Json.Nodes.JsonArray("retired-one", 2, "2026-10-24T00:00:00Z", "Alex", "Say hello first.", true),
                    new System.Text.Json.Nodes.JsonArray("empty-one", 1, "2026-10-24T00:00:00Z", "Alex", "  ", false))
            }).ToJsonString();

        var read = InstructionTable.Read(KustoTable.Read(frames));

        Assert.Equal(new[] { "no-closing-question" }, read.Select(instruction => instruction.Id));
    }
}
