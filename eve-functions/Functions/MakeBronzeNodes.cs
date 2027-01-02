using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Private, run by embed_turn as a turn lands, while Bronze Node is in use: the things somebody named and how they join, by that prompt, beside the words a dictionary finds.
// decision-bronze-nodes-stand-beside-the-dictionaries-rows
public sealed class MakeBronzeNodes(
    Func<CancellationToken, Task<IReadOnlyList<ModelPrompt>>> prompts,
    Func<CancellationToken, Task<bool>> readsEve,
    Func<CancellationToken, Task<KnownNodeTypes>> types,
    Func<ModelPrompt, string> modelOf,
    Func<ModelPrompt, string, string, CancellationToken, Task<(string Text, string Error)>> ask)
{
    // What one turn gave: its rows, what the prompt did, the joins left out, and why a side was not read, which keeps nothing.
    public sealed record Made(IReadOnlyList<BronzeNodeMaking.NodeRow> Nodes, IReadOnlyList<BronzeNodeMaking.EdgeRow> Edges, IReadOnlyList<PromptSteps.Step> Steps, int JoinsDropped, IReadOnlyList<string> Failures, string Used, string Person, long Milliseconds)
    {
        public IReadOnlyList<BronzeNodeMaking.NodeRow> Things => Nodes.Where(node => node.Position != BronzeNodeMaking.NothingFound).ToList();

        // Its line in Logs; `theirs` is what the person's side was kept as, null where it isn't in hand.
        public string Line(IReadOnlyList<string>? theirs)
        {
            int lost = theirs is null ? 0 : Things.Count(node => node.Author == TranscriptLanes.UserAuthor && !BronzeNodeMaking.IsTalking(node.Words, Person) && BronzeNodeMaking.ChunksOf(node.Words, theirs, Person).Count == 0);
            return $"Named {Things.Count} things and {Edges.Count} joins in {Milliseconds} ms, {JoinsDropped} joins dropped, {(theirs is null ? "its memories not in hand" : $"{lost} things in no memory")}, {Used}"
                + (Failures.Count == 0 ? string.Empty : $"; the dictionary's words stand for {string.Join("; ", Failures)}");
        }
    }

    // Null while no such prompt is in use. Given is the words to go by in place of those read here, as a try's are.
    public async Task<Made?> RunAsync(string turnId, string userId, DateTimeOffset said, long write, Func<Task<ChunkQuestions.Turn>> asked, CancellationToken cancellationToken,
        IReadOnlyList<PromptTable.Version>? given = null)
    {
        if ((given is null ? await prompts(cancellationToken).ConfigureAwait(false) : PromptTable.InUse(PromptTable.BronzeNode, given)).FirstOrDefault() is not { } kept)
            return null;
        var clock = Stopwatch.StartNew();
        var known = await types(cancellationToken).ConfigureAwait(false);
        var prompt = known.Told(kept);
        bool both = await readsEve(cancellationToken).ConfigureAwait(false);
        var turn = (await asked().ConfigureAwait(false)) with { Instruction = prompt };
        string model = modelOf(prompt);
        var sides = new List<(string Author, IReadOnlyList<ChunkQuestion> Questions)> { (TranscriptLanes.UserAuthor, ChunkQuestions.OfPerson(turn)) };
        if (both)
            sides.Add((TranscriptLanes.EveAuthor, ChunkQuestions.OfAnswer(turn)));
        var read = await Task.WhenAll(sides.Select(async side =>
        {
            var calls = await Task.WhenAll(side.Questions.Select(async question =>
            {
                var (askedAt, took) = (DateTime.UtcNow, Stopwatch.StartNew());
                var (text, error) = await ask(prompt, turnId, question.Prompt, cancellationToken).ConfigureAwait(false);
                return (Text: text, Error: error, Call: new PromptSteps.Call(askedAt, (int)took.ElapsedMilliseconds));
            })).ConfigureAwait(false);
            string failed = calls.Select(call => call.Error).FirstOrDefault(error => error.Length > 0) ?? string.Empty;
            var reading = failed.Length > 0 ? null : BronzeNodeMaking.Read(calls.Select(call => call.Text).ToList(), known);
            string why = reading is not null ? string.Empty : failed.Length > 0 ? failed : "its reply could not be read";
            return (side.Author, Reading: reading, Why: why, Steps: calls.Select((call, at) => Step(prompt, turnId, call.Call, reading?.Replies[at], why).Naming(known)).ToList());
        })).ConfigureAwait(false);

        var whole = read.Where(side => side.Reading is not null).ToList();
        BronzeNodeMaking.NodeRow Row(string author, BronzeNodeMaking.Node node) => new(userId, turnId, author, node.Position, node.NodeId, node.Words, node.TypeId, model, said.UtcDateTime, write);
        return new Made(
            whole.SelectMany(side => side.Reading!.Nodes.DefaultIfEmpty(new BronzeNodeMaking.Node(BronzeNodeMaking.NothingFound, string.Empty, string.Empty, string.Empty)).Select(node => Row(side.Author, node))).ToList(),
            whole.SelectMany(side => side.Reading!.Edges.Select(edge => new BronzeNodeMaking.EdgeRow(userId, turnId, side.Author, edge.Position, edge.SourceId, edge.Type, edge.TargetId, edge.Kind, edge.Denied, model, said.UtcDateTime, write))).ToList(),
            read.SelectMany(side => side.Steps).ToList(), whole.Sum(side => side.Reading!.JoinsDropped),
            read.Where(side => side.Why.Length > 0).Select(side => $"{(side.Author == TranscriptLanes.UserAuthor ? "the prompt" : "the response")}: {side.Why}").ToList(),
            PromptTable.Used([prompt]), turn.Person, clock.ElapsedMilliseconds);
    }

    private static PromptSteps.Step Step(ModelPrompt prompt, string turnId, PromptSteps.Call call, IReadOnlyList<PromptSteps.Word>? words, string why)
        => new(PromptTable.BronzeNode.Name, prompt.Key, prompt.Place, prompt.Version, words is null ? PromptSteps.Unread : words.Any(word => word.Outcome == PromptSteps.Added) ? PromptSteps.Added : PromptSteps.FoundNothing, [turnId])
            { Words = words ?? [], Why = why, Asked = call };
}
