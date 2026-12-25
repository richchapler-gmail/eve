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

    public static async Task RunAsync(Func<TestInstanceUse.Call, Task<(int Status, string Body)>> ask)
    {
        var body = new JsonObject
        {
            ["userId"] = TestInstanceUse.UserId,
            [ChunkRechunking.SayingsField] = new JsonArray(Turns.Select(turn => (JsonNode?)new JsonObject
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
                ? $"SCRATCH ask {attempt}: misread {string.Join(" / ", rows.Where(row => row?["reason"]?.ToString() == ChunkRechunking.Misread).Select(row => row!["chunk"]))}"
                : $"SCRATCH ask {attempt}: {status} {answer[..Math.Min(300, answer.Length)].ReplaceLineEndings(" ")}";
        }));
        foreach (string line in asked)
            Console.WriteLine(line);
    }
}
