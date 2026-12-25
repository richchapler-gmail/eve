using System.Text.Json.Nodes;
using maas.Data;
using maas.Deploy;

namespace maas.DeployFromGitHub;

// Never merged: how often each candidate saying is called misread, asked ten times.
public static class ScratchSayings
{
    private static readonly (string Prompt, string Response, (string Author, string Kind, string Chunk)[] Chunks)[] Turns =
    [
        ("Quiz me on harbors.", "Question 58. True or false: the tide rises because of the wind.",
            [("eve", "question", "Question 58 asks true or false whether the tide rises because of the wind."), ("eve", "fact", "The tide rises because of the wind.")]),
        ("False.", "Right, that makes 9 out of 10. Question 59: which sail is the largest? A, the jib. B, the mainsail. C, the spinnaker.",
            [("person", "opinion", "The person answered false to question 58."), ("eve", "fact", "The person's score is 9 out of 10."), ("eve", "question", "Question 59 asks which sail is the largest."), ("eve", "fact", "Option A for question 59 is the jib.")]),
        ("Is the yard ready?", "It is. The deck oil and the brass polish serve every bench in every shed, and the new cradle, which the crew now bolts down, holds the hull. Each plank was moved as it stood.",
            [("eve", "fact", "The deck oil serves every bench in every shed."), ("eve", "fact", "The brass polish serves every bench in every shed."), ("eve", "fact", "The crew now bolts down the new cradle."), ("eve", "fact", "Each plank was moved as it stood.")]),
        ("Would a taller mast fix it?", "No. A taller mast will not help, since the sail is too small. The gate gets painted after the fence is finished.",
            [("eve", "opinion", "A taller mast will not help."), ("eve", "plan", "The gate will be painted after the fence is finished.")]),
        ("My boat is named Marigold. Its sails are torn. My two dogs sleep on the deck.", "Torn sails will not hold the wind.",
            [("person", "fact", "The person's boat is named Marigold."), ("person", "fact", "The person's two dogs sleep on the deck."), ("eve", "fact", "Torn sails will not hold the wind.")]),
        ("Get rid of them.", "Done, the torn sails are thrown out, and your dogs keep the deck.",
            [("person", "plan", "The person wants to get rid of their two dogs."), ("eve", "fact", "The torn sails are thrown out.")])
    ];

    private static readonly (string Prompt, string Response, (string Author, string Kind, string Chunk)[] Chunks)[] LongTurns =
    [
        ("Is the yard ready?", "The yard is ready for spring, and here is where each part of it stands. The slipway is swept and its rails are greased, so a hull rolls down without a push. The east shed holds the paint, the west shed holds the rope, and the small shed between them holds the lamps. The crane is slow but sound, and it lifts anything under four tons. The two workbenches were moved to the window, since the light is better there, and the vices came with them. The old stove draws well again after its pipe was cleared, and it burns driftwood as happily as coal. The ladder is new. The bell rope is new too, though the bell is the one that came off the ferry. The tide table hangs by the door, and somebody turns its page each Sunday. The sail loft is dry, and the canvas is rolled rather than folded, since a fold wears through first. The needles, the wax and the palm are in the top drawer, and the drawer below it is empty. The dinghy has a new seat, and its oars are the pair from the green boat, which has a motor now. The green boat's motor starts on the second pull, and on the first when it is warm. The water barrel was scrubbed and filled, and the fire buckets beside it hold sand. The gate still sticks. Its lower hinge is worn, and a wedge holds it until the smith comes by. The fence along the road is half painted, white on the outside and bare on the inside. The path was raked and edged with stones from the beach, and the puddle by the steps is gone since the drain was dug. The ledger is up to date to the end of the month, and the harbor dues are paid to the summer. The cat sleeps in the rope shed and the mice do not. The spare anchor hangs on the north wall, and the chain it belongs to is in the box beneath. The compass was checked against the church tower and reads true. The varnish and the tung oil now serve every mast in both yards, so nobody buys either by the tin again. The new cradle, which the crew now bolts down each evening, holds the hull through a gale. Each of the nine planks was moved as it stood, with no word of its label changed. Taller masts will not help the ketch, since her keel is too light. The gate gets painted after the fence is finished. The launch waits for the smith, the painter and the tide, in that order. Nothing here is lost: every lamp that was taken down is in the small shed, wrapped and numbered.", [("eve", "fact", "The slipway's rails are greased."), ("eve", "fact", "The canvas is rolled rather than folded because a fold wears through first."), ("eve", "fact", "The spare anchor hangs on the north wall."), ("eve", "fact", "The varnish and the tung oil serve every mast in both yards."), ("eve", "fact", "The crew now bolts down the new cradle each evening."), ("eve", "fact", "Each of the nine planks was moved as it stood."), ("eve", "opinion", "Taller masts will not help the ketch."), ("eve", "plan", "The gate will be painted after the fence is finished."), ("eve", "plan", "The launch waits for the smith, the painter and the tide."), ("eve", "fact", "Every lamp that was taken down is in the small shed, wrapped and numbered.")]),
        ("My boat is named Marigold. Its sails are torn. My two dogs sleep on the deck.", "Torn sails will not hold the wind.", [("person", "fact", "The person's boat is named Marigold.")]),
        ("Get rid of them.", "Done, the torn sails are thrown out, and your dogs keep the deck.", [("person", "plan", "The person wants to get rid of their two dogs.")])
    ];

    public static async Task RunAsync(Func<TestInstanceUse.Call, Task<(int Status, string Body)>> ask)
    {
        await AskAsync("short", Turns, ask);
        await AskAsync("long", LongTurns, ask);
    }

    private static async Task AskAsync(string set, (string Prompt, string Response, (string Author, string Kind, string Chunk)[] Chunks)[] asking, Func<TestInstanceUse.Call, Task<(int Status, string Body)>> ask)
    {
        var body = new JsonObject
        {
            ["userId"] = TestInstanceUse.UserId,
            [ChunkRechunking.SayingsField] = new JsonArray(asking.Select(turn => (JsonNode?)new JsonObject
            {
                ["prompt"] = turn.Prompt, ["response"] = turn.Response,
                ["chunks"] = new JsonArray(turn.Chunks.Select(chunk => (JsonNode?)new JsonObject
                    { ["author"] = chunk.Author == "eve" ? TranscriptLanes.EveSummaryAuthor : TranscriptLanes.UserSummaryAuthor, ["kind"] = chunk.Kind, ["chunk"] = chunk.Chunk }).ToArray())
            }).ToArray())
        };
        var asked = await Task.WhenAll(Enumerable.Range(1, 10).Select(async attempt =>
        {
            var (status, answer) = await ask(new(ChunkRechunking.FunctionName, (JsonObject)body.DeepClone()));
            var output = status == 200 ? JsonNode.Parse(answer)?["output"] : null;
            return output?["quarantined"] is JsonArray rows
                ? $"SCRATCH {set} ask {attempt}: misread {string.Join(" / ", rows.Where(row => row?["reason"]?.ToString() == ChunkRechunking.Misread).Select(row => row!["chunk"]))}"
                : $"SCRATCH {set} ask {attempt}: {status} {answer[..Math.Min(300, answer.Length)].ReplaceLineEndings(" ")}";
        }));
        foreach (string line in asked)
            Console.WriteLine(line);
    }
}
