using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Whole Silver memories made from one conversation or a few named turns, by many small calls that each do one narrow thing. A make returns what it would write and
// writes only when told to, and nothing on a clock calls it. decision-whole-silver-is-made-by-many-small-calls
public sealed class SilverTools
{
    // A call that fails or can't be read is asked once more, since the other calls' work would be lost with it.
    private const int TriesPerCall = 2;

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, string, string, CancellationToken, Task<(string Text, string Error, long InputTokens, long OutputTokens)>> _ask;
    private readonly Func<string, string?> _modelOfSize;
    private readonly EmbedTexts _embed;
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> _sendWhole;
    private readonly Func<DateTimeOffset> _now;

    public SilverTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, string, string, CancellationToken, Task<(string Text, string Error, long InputTokens, long OutputTokens)>> ask, Func<string, string?> modelOfSize,
        EmbedTexts embed, Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> sendWhole, Func<DateTimeOffset>? now = null)
    {
        _query = query;
        _ask = ask;
        _modelOfSize = modelOfSize;
        _embed = embed;
        _sendWhole = sendWhole;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    // What one step of a make spent, its calls side by side counted together.
    private sealed class Step
    {
        public int Calls;
        public long InputTokens;
        public long OutputTokens;
        public double Seconds;
    }

    // One make as it runs: the talk, the model every call goes to, and what each step has spent, in the order they began.
    private sealed class Make(SilverMaking.Talk talk, string model)
    {
        public SilverMaking.Talk Talk { get; } = talk;
        public string Model { get; } = model;
        public Stopwatch Clock { get; } = Stopwatch.StartNew();
        public SemaphoreSlim Gate { get; } = new(SilverMaking.MostCallsAtOnce);
        public List<(string Name, Step Step)> Steps { get; } = [];
        public int Calls => Steps.Sum(each => each.Step.Calls);

        public Step Begin(string name)
        {
            lock (Steps)
            {
                if (Steps.FirstOrDefault(each => each.Name == name).Step is { } begun)
                    return begun;
                Steps.Add((name, new Step()));
                return Steps[^1].Step;
            }
        }
    }

    // A step that did not answer, which ends the make: a memory that one look never judged was never passed.
    private sealed class StepFailed(string step, string why) : Exception($"{step} {why}");

    // A matter as it ended: its words, the labels it rests on, the kind of a memory kept, and why one was not.
    private sealed record Matter(string Words, string Kind, IReadOnlyList<string> Cites, string Why)
    {
        public bool Kept => Why.Length == 0;

        // What code found wrong with a memory one call wrote and nobody mended, shown beside it.
        public IReadOnlyList<string> Faults { get; init; } = [];
    }

    private static bool Asked(JsonObject body, string field) => body[field] is JsonValue value && value.TryGetValue(out bool yes) && yes;

    private static JsonObject Said(string message) => new() { ["message"] = message };

    private static JsonArray Listed(IEnumerable<string> values) => new(values.Select(value => (JsonNode)JsonValue.Create(value)!).ToArray());

    // MCP tool: the whole Silver memories one conversation or named turns make, with what was dropped and why, everything behind each, and what it cost.
    public async Task<JsonNode?> MakeSilverChunksAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (GraphDrawing.Text(body, NameAskingUser.UserIdField) is not { Length: > 0 } userId)
            return Said("No person was named, so no memories are made.");
        var asked = OperationalAnswer.Strings(body, SilverMaking.TurnsField).Distinct(StringComparer.Ordinal).ToList();
        string conversation = GraphDrawing.Text(body, SilverMaking.ConversationField).Trim();
        if ((asked.Count == 0) == (conversation.Length == 0) || asked.Count > SilverMaking.MostTurns)
            return Said($"Name either one conversation or from 1 to {SilverMaking.MostTurns} turns, by id; nothing was read.");
        string zoneName = GraphDrawing.Text(body, SilverMaking.TimeZoneField).Trim();
        var zone = TimeZoneInfo.Utc;
        if (zoneName.Length > 0 && !TimeZoneInfo.TryFindSystemTimeZoneById(zoneName, out zone!))
            return Said($"{zoneName} is no time zone, and a wrong one would misdate every memory; nothing was read.");

        string size = GraphDrawing.Text(body, SilverMaking.SizeField).Trim() is { Length: > 0 } sized ? sized : JobModels.Sizes[0];
        if (_modelOfSize(size) is not { } model)
            return Said($"{size} is no size: it is one of {string.Join(", ", JobModels.Sizes)}; nothing was read.");
        bool once = Asked(body, SilverMaking.OnceField), write = Asked(body, SilverMaking.WriteField);
        if (once && write)
            return Said("One call asked once is only for comparison, since nothing checks what it writes; nothing was made.");

        var (turns, before) = SilverMaking.Turns(await _query(SilverMaking.TurnsQuery(userId, asked, conversation), cancellationToken).ConfigureAwait(false));
        if (turns.Count == 0)
            return Said("None of that is yours or holds a turn, so no memories are made.");
        var pieces = SilverMaking.Pieces(turns);
        int piece = body[SilverMaking.PieceField] is JsonValue asks && asks.TryGetValue(out int number) ? number : 1;
        if (piece < 1 || piece > pieces.Count)
            return Said($"That talk is read in {pieces.Count} pieces, so piece is from 1 to {pieces.Count}; nothing was made.");
        if (piece > 1)
            before = pieces[piece - 2].TakeLast(SilverMaking.TurnsBefore).ToList();
        turns = pieces[piece - 1];
        var ids = turns.Select(turn => turn.TranscriptId).ToList();
        var bronzeRead = _query(SilverMaking.BronzeQuery(userId, ids), cancellationToken);
        var namesRead = _query(SilverMaking.NamesQuery(userId, ids), cancellationToken);
        var personRead = _query(TurnSummary.PersonNameQuery(userId), cancellationToken);
        var ratesRead = _query(CostQuery.BuildRates(EveTables.Rates), cancellationToken);
        await Task.WhenAll(bronzeRead, namesRead, personRead, ratesRead).ConfigureAwait(false);
        var bronze = (await bronzeRead.ConfigureAwait(false)).Select(SilverMaking.BronzeOf).ToList();
        string person = (await personRead.ConfigureAwait(false)).Select(row => row.Text("Name")?.Trim()).FirstOrDefault(name => name is { Length: > 0 }) ?? "the person";
        var known = await KnownAsync(userId, ids, (await namesRead.ConfigureAwait(false)).Select(row => row.Text("Name") ?? string.Empty).Where(name => name.Length > 0).ToList(), bronze, cancellationToken).ConfigureAwait(false);

        var make = new Make(new SilverMaking.Talk(person, zone, turns, before, known), model);
        var talk = make.Talk;
        int characters = SilverMaking.Told(talk).Length;
        if (characters > SilverMaking.MostCharacters)
            return Said($"Those turns hold {characters} characters and {SilverMaking.MostCharacters} are read at a time, so name fewer turns; nothing was made.");
        var rates = CostRateTable.FromRateRows(await ratesRead.ConfigureAwait(false));

        IReadOnlyList<Matter> matters;
        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            stop.CancelAfter(SilverMaking.Longest);
            try
            {
                matters = once ? await OnceAsync(make, stop.Token).ConfigureAwait(false) : await MattersAsync(make, stop.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is StepFailed || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                string why = error is StepFailed ? error.Message : $"it ran past {SilverMaking.Longest.TotalSeconds:0} seconds, so name fewer turns";
                AnswerInvoke.FailureLog?.Warn($"{SilverMaking.FunctionName}: nothing made from {turns.Count} turns after {make.Calls} calls: {why}", LogTypes.Function);
                return Costed(new JsonObject { ["message"] = $"Nothing was made: {why}", ["written"] = false }, make, rates);
            }
        }

        var kept = matters.Where(matter => matter.Kept).ToList();
        IReadOnlyList<string> TurnsOf(Matter matter) => matter.Cites.Select(talk.TurnOf).OfType<SilverMaking.Turn>().Select(turn => turn.TranscriptId).ToList();
        var (vectors, unfound) = await VectorsAsync(matters.Select(matter => MemoryVectors.TextOf(matter.Words)).ToList(), cancellationToken).ConfigureAwait(false);
        var told = SilverMaking.MattersOf(bronze, matters.Select((matter, at) => (TurnsOf(matter), vectors[at])).ToList());
        IReadOnlyList<SilverMaking.Bronze> BronzeOf(int at) => bronze.Where((_, index) => told[index] == at).ToList();

        string wrote = "nothing was written";
        bool written = false;
        if (write && kept.Count > 0)
            (written, wrote) = await WriteAsync(userId, make, matters.Select((matter, at) => (matter, TurnsOf(matter), BronzeOf(at), vectors[at])).Where(each => each.matter.Kept).ToList(), unfound, cancellationToken).ConfigureAwait(false);

        JsonObject Shown(Matter matter, int at)
        {
            var shown = new JsonObject { [matter.Kept ? "memory" : "about"] = matter.Words };
            shown[matter.Kept ? "kind" : "why"] = matter.Kept ? matter.Kind : matter.Why;
            shown["transcriptIds"] = Listed(TurnsOf(matter));
            shown["bronze"] = new JsonArray(BronzeOf(at).Select(chunk => (JsonNode)new JsonObject { ["id"] = chunk.Key, ["chunk"] = chunk.Chunk }).ToArray());
            if (matter.Kept)
                shown["known"] = Listed(matter.Cites.Where(label => known.Any(fact => fact.Label == label)));
            if (once)
                shown["faults"] = Listed(matter.Faults);
            return shown;
        }
        var used = kept.SelectMany(matter => matter.Cites).ToHashSet(StringComparer.Ordinal);
        string message = $"{kept.Count} Silver memories from {turns.Count} turns and {bronze.Count} Bronze, {matters.Count - kept.Count} matters dropped, {make.Calls} calls, {wrote}"
            + (pieces.Count > 1 ? $"; piece {piece} of {pieces.Count}" : string.Empty)
            + (unfound.Length > 0 ? $"; which Bronze stands behind which could not be told by meaning: {unfound}" : string.Empty);
        // The counts alone, since a memory's words are the person's and Logs is read by others.
        AnswerInvoke.FailureLog?.Info($"{SilverMaking.FunctionName}: {message}, in {make.Clock.Elapsed.TotalSeconds:0} s on {model}", LogTypes.Function);
        return Costed(new JsonObject
        {
            ["message"] = message,
            ["written"] = written,
            ["piece"] = piece, ["pieces"] = pieces.Count,
            ["from"] = turns[0].Said.UtcDateTime.ToString("o"), ["to"] = turns[^1].Said.UtcDateTime.ToString("o"),
            ["kept"] = new JsonArray(matters.Select((matter, at) => (matter, at)).Where(each => each.matter.Kept).Select(each => (JsonNode)Shown(each.matter, each.at)).ToArray()),
            ["dropped"] = new JsonArray(matters.Select((matter, at) => (matter, at)).Where(each => !each.matter.Kept).Select(each => (JsonNode)Shown(each.matter, each.at)).ToArray()),
            ["untold"] = Listed(bronze.Where((_, index) => told[index] < 0).Select(chunk => chunk.Key)),
            ["known"] = new JsonArray(known.Select(fact => (JsonNode)new JsonObject
            {
                ["label"] = fact.Label, ["memory"] = fact.Memory, ["said"] = talk.DayOf(fact.Said), ["foundFor"] = fact.Names.Count > 0 ? string.Join(", ", fact.Names) : "what was said", ["similarity"] = Math.Round(fact.Similarity, 4), ["used"] = used.Contains(fact.Label),
            }).ToArray()),
        }, make, rates);
    }

    private JsonObject Costed(JsonObject answer, Make make, CostRateTable rates)
    {
        // Null when the model has no price, which must never read as free.
        JsonNode? Dollars(long input, long output) => ChunkingComparison.Cost(rates, make.Model, _now(), input, output) is { } cost ? JsonValue.Create(Math.Round(cost, 6)) : null;
        long input = make.Steps.Sum(each => each.Step.InputTokens), output = make.Steps.Sum(each => each.Step.OutputTokens);
        answer["model"] = make.Model;
        answer["calls"] = make.Calls;
        answer["inputTokens"] = input;
        answer["outputTokens"] = output;
        answer["dollars"] = Dollars(input, output);
        answer["seconds"] = Math.Round(make.Clock.Elapsed.TotalSeconds, 1);
        answer["steps"] = new JsonArray(make.Steps.Select(each => (JsonNode)new JsonObject
        {
            ["step"] = each.Name, ["calls"] = each.Step.Calls, ["inputTokens"] = each.Step.InputTokens, ["outputTokens"] = each.Step.OutputTokens,
            ["dollars"] = Dollars(each.Step.InputTokens, each.Step.OutputTokens), ["longestSeconds"] = Math.Round(each.Step.Seconds, 1),
        }).ToArray());
        return answer;
    }

    // One model asked once with every rule, kept as it answers with what code finds wrong beside it, to hold the small calls against.
    private async Task<IReadOnlyList<Matter>> OnceAsync(Make make, CancellationToken cancellationToken)
    {
        var talk = make.Talk;
        var reply = await AskAsync(make, "Write Once", SilverMaking.Once(talk.Person), SilverMaking.Told(talk), text => SilverMaking.ReadOnce(talk, text), cancellationToken).ConfigureAwait(false);
        return reply.Silver.Select(draft => Kept(draft) with { Faults = SilverMaking.Faults(talk, draft) }).Concat(reply.Dropped.Select(Dropped)).ToList();
    }

    // Find the matters, write each, look at them all, mend what a look or the code refused, and look again; then once more for what is still thin.
    // A look only refuses or lists. What is refused twice is dropped, and a memory that was right and only thin is never lost for being made fuller.
    private async Task<IReadOnlyList<Matter>> MattersAsync(Make make, CancellationToken cancellationToken)
    {
        var talk = make.Talk;
        var found = await AskAsync(make, "Find", SilverMaking.Find(talk.Person), SilverMaking.Told(talk), SilverMaking.ReadFinder, cancellationToken).ConfigureAwait(false);
        var ended = found.Dropped.Select(Dropped).ToList();
        var written = await WriteEachAsync(make, "Write", found.Matters, ended, cancellationToken).ConfigureAwait(false);

        var missingRead = AskAsync(make, "What Is Missing", SilverMaking.WhatIsMissing(talk.Person), SilverMaking.LookPrompt(talk, written), SilverMaking.ReadMissing, cancellationToken);
        var refusedRead = RefusalsAsync(make, written, cancellationToken);
        var thinRead = ThinAsync(make, written, cancellationToken);
        await Task.WhenAll(missingRead, refusedRead, thinRead).ConfigureAwait(false);
        var missing = await missingRead.ConfigureAwait(false);
        var refused = await refusedRead.ConfigureAwait(false);
        var thin = await thinRead.ConfigureAwait(false);

        var standing = written.Where((_, at) => refused[at].Count == 0 && thin[at].Count == 0).ToList();
        var toFill = written.Select((draft, at) => (draft, at)).Where(each => refused[each.at].Count == 0 && thin[each.at].Count > 0).ToList();
        var toRight = written.Select((draft, at) => (draft, at)).Where(each => refused[each.at].Count > 0).ToList();
        var writing = WriteEachAsync(make, "Write Missing", missing, ended, cancellationToken);
        var filling = FillAsync(make, toFill.Select(each => (each.draft, thin[each.at])).ToList(), cancellationToken);
        var righting = Task.WhenAll(toRight.Select(each => TryMendAsync(make, "Rewrite", SilverMaking.Rewrite(talk.Person), each.draft, refused[each.at].Concat(thin[each.at].Select(add => $"It leaves out: {add.Add}")).ToList(),
            thin[each.at].SelectMany(add => add.Cites), cancellationToken)));
        await Task.WhenAll(writing, filling, righting).ConfigureAwait(false);
        foreach (var (each, made) in toRight.Zip(await righting.ConfigureAwait(false)))
            if (made.Draft is null)
                ended.Add(new Matter(each.draft.Memory, string.Empty, each.draft.Cites, $"refused: {string.Join(" ", refused[each.at])} Not written again: {made.Why}"));

        // Before is what a memory goes back to when its new words are refused, or null when it had none that stood.
        var again = (await filling.ConfigureAwait(false)).Select(each => (Draft: each.New, Before: (SilverMaking.Draft?)each.Old))
            .Concat((await righting.ConfigureAwait(false)).Where(made => made.Draft is not null).Select(made => (Draft: made.Draft!, Before: (SilverMaking.Draft?)null)))
            .Concat((await writing.ConfigureAwait(false)).Select(draft => (Draft: draft, Before: (SilverMaking.Draft?)null))).ToList();
        standing.AddRange(await StandAsync(make, again, ended, cancellationToken).ConfigureAwait(false));

        if (again.Count > 0 && make.Clock.Elapsed < SilverMaking.LatestFuller)
        {
            var still = await ThinAsync(make, standing, cancellationToken).ConfigureAwait(false);
            var fuller = await FillAsync(make, standing.Select((draft, at) => (draft, still[at])).Where(each => each.Item2.Count > 0).ToList(), cancellationToken).ConfigureAwait(false);
            var untouched = standing.Where((_, at) => still[at].Count == 0).ToList();
            standing = untouched.Concat(await StandAsync(make, fuller.Select(each => (each.New, (SilverMaking.Draft?)each.Old)).ToList(), ended, cancellationToken).ConfigureAwait(false)).ToList();
        }
        return standing.Select(Kept).Concat(ended).ToList();
    }

    private static Matter Kept(SilverMaking.Draft draft) => new(draft.Memory, draft.Kind, draft.Cites, string.Empty);

    private static Matter Dropped(SilverMaking.Matter matter) => new(matter.About, string.Empty, matter.Cites, matter.Why.Length > 0 ? matter.Why : "no reason given");

    // Each matter written by a call of its own, given its own turns alone; one that got no memory goes to ended with why, and never ends the others.
    private async Task<IReadOnlyList<SilverMaking.Draft>> WriteEachAsync(Make make, string step, IReadOnlyList<SilverMaking.Matter> matters, List<Matter> ended, CancellationToken cancellationToken)
    {
        var made = await Task.WhenAll(matters.Select(async matter =>
        {
            var about = make.Talk.About(matter.Cites);
            return about.Turns.Count == 0 ? new SilverMaking.Written(null, "names no turn it was said in")
                : await TryAsync(make, step, SilverMaking.Write(make.Talk.Person), SilverMaking.MatterPrompt(about, matter.About), matter.Cites, cancellationToken).ConfigureAwait(false);
        })).ConfigureAwait(false);
        lock (ended)
            ended.AddRange(matters.Zip(made).Where(each => each.Second.Draft is null).Select(each => new Matter(each.First.About, string.Empty, each.First.Cites, each.Second.Why)));
        return made.Select(each => each.Draft).OfType<SilverMaking.Draft>().ToList();
    }

    private Task<SilverMaking.Written> TryMendAsync(Make make, string step, string instruction, SilverMaking.Draft draft, IReadOnlyList<string> reasons, IEnumerable<string> alsoCites, CancellationToken cancellationToken)
    {
        var cites = draft.Cites.Concat(alsoCites).Distinct(StringComparer.Ordinal).ToList();
        // A memory that named no turn is mended from the whole talk, since none of its own is known.
        var about = make.Talk.About(cites);
        return TryAsync(make, step, instruction, SilverMaking.MendPrompt(about.Turns.Count > 0 ? about : make.Talk, draft.Memory, reasons), cites, cancellationToken);
    }

    // Each thin memory with its fuller words, or left out when it got none, which its caller reads as staying as it was.
    private async Task<IReadOnlyList<(SilverMaking.Draft Old, SilverMaking.Draft New)>> FillAsync(Make make, IReadOnlyList<(SilverMaking.Draft Draft, IReadOnlyList<(string Add, IReadOnlyList<string> Cites)> Adds)> thin, CancellationToken cancellationToken)
    {
        var made = await Task.WhenAll(thin.Select(each => TryMendAsync(make, "Fuller", SilverMaking.Fuller(make.Talk.Person), each.Draft, each.Adds.Select(add => add.Add).ToList(), each.Adds.SelectMany(add => add.Cites), cancellationToken))).ConfigureAwait(false);
        return thin.Zip(made).Select(each => (each.First.Draft, each.Second.Draft ?? each.First.Draft)).ToList();
    }

    // What stands of new words once looked at: those that pass, and in place of those refused what was there before, or nothing, with why.
    private async Task<IReadOnlyList<SilverMaking.Draft>> StandAsync(Make make, IReadOnlyList<(SilverMaking.Draft Draft, SilverMaking.Draft? Before)> made, List<Matter> ended, CancellationToken cancellationToken)
    {
        var looked = made.Where(each => !ReferenceEquals(each.Draft, each.Before)).ToList();
        var refused = await RefusalsAsync(make, looked.Select(each => each.Draft).ToList(), cancellationToken).ConfigureAwait(false);
        var standing = made.Where(each => ReferenceEquals(each.Draft, each.Before)).Select(each => each.Draft).ToList();
        for (int at = 0; at < looked.Count; at++)
        {
            if (refused[at].Count == 0)
                standing.Add(looked[at].Draft);
            else if (looked[at].Before is { } before)
                standing.Add(before);
            else
                ended.Add(new Matter(looked[at].Draft.Memory, string.Empty, looked[at].Draft.Cites, $"refused after mending: {string.Join(" ", refused[at])}"));
        }
        return standing;
    }

    // Why each memory is refused, by the code and by the two looks; empty for one that passes.
    private async Task<IReadOnlyList<IReadOnlyList<string>>> RefusalsAsync(Make make, IReadOnlyList<SilverMaking.Draft> drafts, CancellationToken cancellationToken)
    {
        if (drafts.Count == 0)
            return [];
        string person = make.Talk.Person, prompt = SilverMaking.LookPrompt(make.Talk, drafts, proofs: true);
        var looks = await Task.WhenAll(new[] { ("Who, What, When", SilverMaking.WhoWhatWhen(person)), ("Is It Really So", SilverMaking.IsItReallySo(person)) }
            .Select(look => AskAsync(make, look.Item1, look.Item2, prompt, text => SilverMaking.ReadVerdicts(text, drafts.Count), cancellationToken))).ConfigureAwait(false);
        return drafts.Select((draft, at) => (IReadOnlyList<string>)SilverMaking.Faults(make.Talk, draft).Concat(looks.Where(look => look.ContainsKey(at)).Select(look => look[at])).ToList()).ToList();
    }

    // What each memory leaves out, empty for one that is whole.
    private async Task<IReadOnlyList<IReadOnlyList<(string Add, IReadOnlyList<string> Cites)>>> ThinAsync(Make make, IReadOnlyList<SilverMaking.Draft> drafts, CancellationToken cancellationToken)
    {
        if (drafts.Count == 0)
            return [];
        var thin = await AskAsync(make, "What Is Thin", SilverMaking.WhatIsThin(make.Talk.Person), SilverMaking.LookPrompt(make.Talk, drafts), text => SilverMaking.ReadThin(text, drafts.Count), cancellationToken).ConfigureAwait(false);
        return drafts.Select((_, at) => (IReadOnlyList<(string Add, IReadOnlyList<string> Cites)>)thin.Where(each => each.Place == at).Select(each => (each.Add, each.Cites)).ToList()).ToList();
    }

    // One memory's own call: a failure is that memory's alone, said as its reason. A memory that names no turn is given those it was asked about.
    private async Task<SilverMaking.Written> TryAsync(Make make, string step, string instruction, string prompt, IReadOnlyList<string> cites, CancellationToken cancellationToken)
    {
        try
        {
            var written = await AskAsync(make, step, instruction, prompt, text => SilverMaking.ReadWritten(make.Talk, text), cancellationToken).ConfigureAwait(false);
            return written.Draft is { } draft && !draft.Cites.Any(label => make.Talk.TurnOf(label) is not null) ? written with { Draft = draft with { Cites = cites } } : written;
        }
        catch (StepFailed failed)
        {
            return new SilverMaking.Written(null, failed.Message);
        }
    }

    private async Task<TReply> AskAsync<TReply>(Make make, string name, string instruction, string prompt, Func<string, TReply?> read, CancellationToken cancellationToken) where TReply : class
    {
        var step = make.Begin(name);
        string why = string.Empty;
        await make.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (int attempt = 0; attempt < TriesPerCall; attempt++)
            {
                var clock = Stopwatch.StartNew();
                var (text, error, inputTokens, outputTokens) = await _ask(make.Model, instruction, prompt, cancellationToken).ConfigureAwait(false);
                lock (step)
                {
                    step.Calls++;
                    step.InputTokens += inputTokens;
                    step.OutputTokens += outputTokens;
                    step.Seconds = Math.Max(step.Seconds, clock.Elapsed.TotalSeconds);
                }
                if (error.Length == 0 && read(text) is { } reply)
                    return reply;
                why = error.Length > 0 ? $"failed: {error}" : "gave an answer that could not be read";
            }
        }
        finally
        {
            make.Gate.Release();
        }
        throw new StepFailed(name, why);
    }

    // The known facts these turns lean on, found by what each name in them is and by what was said.
    private async Task<IReadOnlyList<SilverMaking.Known>> KnownAsync(string userId, IReadOnlyList<string> turns, IReadOnlyList<string> names, IReadOnlyList<SilverMaking.Bronze> bronze, CancellationToken cancellationToken)
    {
        var (vectors, _) = await VectorsAsync(names.Select(SilverMaking.WhoIs).ToList(), cancellationToken).ConfigureAwait(false);
        var found = names.Zip(vectors).Where(pair => pair.Second.Count > 0).ToList();
        // Every so many when there are too many, so a long talk's last turns are searched for as its first are.
        var held = bronze.Where(chunk => chunk.Vector.Count > 0).ToList();
        int every = 1 + (held.Count - 1) / SilverMaking.MostChunksCompared;
        var compared = held.Where((_, at) => at % every == 0).ToList();
        var searches = found.Select(pair => pair.Second).Concat(compared.Select(chunk => chunk.Vector)).ToList();
        return searches.Count == 0 ? []
            : SilverMaking.KnownFacts(await _query(SilverMaking.KnownQuery(userId, turns, searches), cancellationToken).ConfigureAwait(false), found.Select(pair => pair.First).ToList(), compared.Select(chunk => chunk.TranscriptId).ToList());
    }

    // A vector for each text, empty for one that got none, with the reason.
    private async Task<(IReadOnlyList<IReadOnlyList<double>> Vectors, string Refusal)> VectorsAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        if (texts.Count == 0)
            return ([], string.Empty);
        try
        {
            var vectors = await _embed(texts, cancellationToken).ConfigureAwait(false);
            return (vectors.Select(vector => (IReadOnlyList<double>)(vector.Vector ?? [])).ToList(), vectors.FirstOrDefault(vector => vector.Vector is null)?.Refusal ?? string.Empty);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return (texts.Select(_ => (IReadOnlyList<double>)[]).ToList(), ExceptionText.Of(error));
        }
    }

    // The memories kept, each with its vector and all in one piece, or none. Silver already made from the same Bronze is left as it stands.
    private async Task<(bool Written, string Wrote)> WriteAsync(string userId, Make make, IReadOnlyList<(Matter Matter, IReadOnlyList<string> Turns, IReadOnlyList<SilverMaking.Bronze> Bronze, IReadOnlyList<double> Vector)> kept, string unfound, CancellationToken cancellationToken)
    {
        // Recall finds a whole memory by its own vector, so one written without it would be kept and never found.
        if (unfound.Length > 0 || kept.Any(each => each.Vector.Count == 0))
            return (false, "nothing was written, since a memory got no vector");
        var made = _now();
        var records = kept.SelectMany(each =>
        {
            var row = new ChunkRechunking.SilverRow(userId, ChunkRechunking.SilverIdOf(userId, string.Empty, each.Matter.Words), string.Empty, each.Matter.Words, each.Matter.Kind, true, each.Bronze.Count, each.Bronze.Select(chunk => chunk.Key).ToList(), each.Turns,
                make.Talk.Turns.Where(turn => each.Turns.Contains(turn.TranscriptId, StringComparer.Ordinal)).Min(turn => turn.Said).UtcDateTime, null, true, make.Model, made.UtcDateTime)
                { Embedding = each.Vector.Select(value => Math.Round(value, RecallQueries.VectorPlaces)).ToList() };
            return new[] { SendEvent.Encode(row, SendEvent.SilverChunkKind), SendEvent.Encode(MemoryVectors.Record(MemoryVectors.TextOf(each.Matter.Words), each.Vector, made), SendEvent.EntityVectorKind) };
        }).ToList();
        return await _sendWhole(records, cancellationToken).ConfigureAwait(false) ? (true, "written") : (false, "too large to be written in one piece, so nothing was written");
    }
}
