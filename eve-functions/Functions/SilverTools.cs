using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Private, run by refine_chunks: one person's new talk made into Silver by four steps, each a prompt's: find the matters, write one, check it, and write it again if refused.
// This carries words from one prompt to the next and saves what comes back. decision-whole-silver-is-made-by-many-small-calls
public sealed class SilverTools
{
    // A call that fails or can't be read is asked once more, since the other calls' work would be lost with it.
    private const int TriesPerCall = 2;

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, string, CancellationToken, Task<(string Text, string Error)>> _ask;
    private readonly string _model;
    private readonly EmbedTexts _embed;
    private readonly Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> _prompts;
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> _sendWhole;
    private readonly Func<DateTimeOffset> _now;

    public SilverTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, string, CancellationToken, Task<(string Text, string Error)>> ask, string model,
        EmbedTexts embed, Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> sendWhole, Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> prompts, Func<DateTimeOffset>? now = null)
    {
        _query = query;
        _ask = ask;
        _model = model;
        _embed = embed;
        _sendWhole = sendWhole;
        _prompts = prompts;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    // What one read made: how many turns waited and since when, how many it read, and why it wrote nothing where it failed, when the next run reads them again.
    public sealed record Made(long Waiting, DateTimeOffset? Oldest, int TurnsRead, int Written, string Message, string Failure = "");

    // A step that did not answer, which ends the read with nothing written.
    public sealed class StepFailed(string step, string why) : Exception($"{step} {why}");

    // A person's next turns made into Silver and their mark moved past them, all in one send or none of it.
    public async Task<Made> MakeSilverAsync(string userId, TimeSpan longest, CancellationToken cancellationToken)
    {
        var waiting = (await _query(SilverMaking.UnreadQuery(userId), cancellationToken).ConfigureAwait(false))
            .Select(row => (TranscriptId: row.Text("TranscriptId") ?? string.Empty, Written: row.Time("Written") ?? DateTimeOffset.MinValue, Waiting: (long)row.Int("Waiting"))).ToList();
        if (waiting.Count == 0)
            return new Made(0, null, 0, 0, "Nothing new was said, so no Silver was made.");
        var (count, oldest) = (waiting[0].Waiting, waiting[0].Written);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(longest);
        try
        {
            var (read, written, message) = await MakeAsync(userId, waiting.Select(turn => (turn.TranscriptId, turn.Written)).ToList(), stop.Token).ConfigureAwait(false);
            return new Made(count, oldest, read, written, message);
        }
        catch (Exception error) when (error is StepFailed || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            string why = error is StepFailed ? error.Message : $"it ran past {longest.TotalSeconds:0} seconds";
            return new Made(count, oldest, 0, 0, $"{SilverMaking.FailedPrefix}{why}", why);
        }
    }

    private async Task<(int Read, int Written, string Message)> MakeAsync(string userId, IReadOnlyList<(string TranscriptId, DateTimeOffset Written)> waiting, CancellationToken cancellationToken)
    {
        int padding = RecallRankSetting.SilverPaddingBefore.Count(await _query(RecallRankSetting.SilverPaddingBefore.LiveQuery, cancellationToken).ConfigureAwait(false));
        var rows = await _query(SilverMaking.TurnsQuery(userId, waiting.Select(turn => turn.TranscriptId).ToList(), padding), cancellationToken).ConfigureAwait(false);
        var ids = SilverMaking.Fitting(waiting.Select(turn => turn.TranscriptId).ToList(), rows);
        var read = waiting.Take(ids.Count).ToList();
        var (turns, before) = SilverMaking.Turns(rows.Where(row => row.Text("Row") != "own" || ids.Contains(row.Text("TranscriptId"), StringComparer.Ordinal)).ToList());

        var bronzeRead = _query(SilverMaking.BronzeQuery(userId, ids), cancellationToken);
        var personRead = _query(TurnSummary.PersonNameQuery(userId), cancellationToken);
        await Task.WhenAll(bronzeRead, personRead).ConfigureAwait(false);
        string person = (await personRead.ConfigureAwait(false)).Select(row => row.Text("Name")?.Trim()).FirstOrDefault(name => name is { Length: > 0 }) ?? "the person";
        var talk = new SilverMaking.Talk(person, DisplayTimeZoneSettings.ResolveZone(DisplayTimeZoneSettings.DefaultZone) ?? TimeZoneInfo.Utc, turns, before, SilverMaking.BronzeOf(await bronzeRead.ConfigureAwait(false)), padding);

        // Read once a making, so its first call and its last go by the same words.
        var versions = await _prompts(cancellationToken).ConfigureAwait(false);
        // Every turn's answer may have been taken back, which leaves nothing to ask about and the mark still to move.
        var (kept, found) = turns.Count == 0 ? ([], 0) : await KeptAsync((prompt, given, token) => _ask(prompt, given, token), talk, prompt => PromptTable.InForce(prompt, versions).For(person), cancellationToken).ConfigureAwait(false);
        var made = _now();
        var vectors = kept.Count == 0 ? [] : await _embed(kept.Select(draft => MemoryVectors.TextOf(draft.Memory)).ToList(), cancellationToken).ConfigureAwait(false);
        // Recall finds a whole memory by its own vector, so one written without it would be kept and never found.
        if (vectors.FirstOrDefault(vector => vector.Vector is not { Count: > 0 }) is { } unfound)
            throw new StepFailed("Embedding", $"gave a memory no vector: {unfound.Refusal}");

        var records = kept.Zip(vectors).SelectMany(each => new[] { SendEvent.Encode(Row(userId, talk, each.First, each.Second.Vector!, made), SendEvent.SilverChunkKind),
            SendEvent.Encode(MemoryVectors.Record(MemoryVectors.TextOf(each.First.Memory), each.Second.Vector!, made), SendEvent.EntityVectorKind) });
        if (!await _sendWhole([.. records, SendEvent.Encode(SilverMaking.Mark(userId, read, made, _model), SendEvent.SilverChunkKind)], cancellationToken).ConfigureAwait(false))
            throw new StepFailed("Writing", $"{kept.Count} memories was too large for one send");
        return (read.Count, kept.Count, $"{read.Count} turns read, {found} matters found, {kept.Count} Silver written, {PromptTable.Used(SilverMaking.Prompts, versions)}");
    }

    // A memory as it is kept, with the turns and the Bronze it names.
    private ChunkRechunking.SilverRow Row(string userId, SilverMaking.Talk talk, SilverMaking.Draft draft, IReadOnlyList<double> vector, DateTimeOffset made)
    {
        var about = talk.About(draft.Cites);
        var keys = talk.Beneath(draft).Select(chunk => chunk.Key).ToList();
        return new ChunkRechunking.SilverRow(userId, ChunkRechunking.SilverIdOf(userId, string.Empty, draft.Memory), string.Empty, draft.Memory, draft.Kind, true, keys.Count, keys,
            about.Turns.Select(turn => turn.TranscriptId).ToList(), about.Turns.Min(turn => turn.Said).UtcDateTime, null, true, _model, made.UtcDateTime)
            { Embedding = vector.Select(value => Math.Round(value, RecallQueries.VectorPlaces)).ToList() };
    }

    // What a prompt is asked and gives back, or why it gave nothing.
    public delegate Task<(string Text, string Error)> Ask(ModelPrompt instruction, string prompt, CancellationToken cancellationToken);

    // Find the matters, write each, check them all, write again what a check refused, and check that once more: what is refused twice is dropped.
    // Nothing is written here, so try_prompts runs these same steps.
    public static async Task<(IReadOnlyList<SilverMaking.Draft> Kept, int Found)> KeptAsync(Ask model, SilverMaking.Talk talk, Func<ModelPrompt, ModelPrompt> inForce, CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(SilverMaking.MostCallsAtOnce);
        async Task<(string Text, string Error)> ask(ModelPrompt instruction, string prompt, CancellationToken token)
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try { return await model(instruction, prompt, token).ConfigureAwait(false); }
            finally { gate.Release(); }
        }
        var matters = await AskAsync(ask, inForce(SilverMaking.Find), SilverMaking.Told(talk), SilverMaking.ReadFinder, cancellationToken).ConfigureAwait(false);
        var written = await WriteAsync(ask, talk, inForce(SilverMaking.Write), matters.Select(matter => (matter.Cites, (Func<SilverMaking.Talk, string>)(about => SilverMaking.MatterPrompt(about, matter.About)))), cancellationToken).ConfigureAwait(false);
        var refused = await RefusalsAsync(ask, talk, inForce, written, cancellationToken).ConfigureAwait(false);

        var again = await WriteAsync(ask, talk, inForce(SilverMaking.Rewrite), written.Select((draft, at) => (draft, at)).Where(each => refused[each.at].Count > 0)
            .Select(each => (each.draft.Cites, (Func<SilverMaking.Talk, string>)(about => SilverMaking.MendPrompt(about, each.draft.Memory, refused[each.at])))), cancellationToken).ConfigureAwait(false);
        var refusedAgain = await RefusalsAsync(ask, talk, inForce, again, cancellationToken).ConfigureAwait(false);
        return (written.Where((_, at) => refused[at].Count == 0).Concat(again.Where((_, at) => refusedAgain[at].Count == 0)).ToList(), matters.Count);
    }

    // Each memory written by a call of its own, given its own turns alone. One whose reply could not be read twice is left out, since asking for ever would hold back every turn after it.
    private static async Task<IReadOnlyList<SilverMaking.Draft>> WriteAsync(Ask ask, SilverMaking.Talk talk, ModelPrompt instruction, IEnumerable<(IReadOnlyList<string> Cites, Func<SilverMaking.Talk, string> Prompt)> asked, CancellationToken cancellationToken)
    {
        var made = await Task.WhenAll(asked.Select(async each =>
        {
            var about = talk.About(each.Cites);
            if (about.Turns.Count == 0)
                return null;
            var draft = (await AskAsync(ask, instruction, each.Prompt(about), SilverMaking.ReadWritten, cancellationToken, unread: new SilverMaking.Written(null, "could not be read")).ConfigureAwait(false)).Draft;
            // One that names no turn stands on those it was asked about.
            return draft is null || draft.Cites.Any(label => talk.TurnOf(label) is not null) ? draft : draft with { Cites = each.Cites };
        })).ConfigureAwait(false);
        return made.OfType<SilverMaking.Draft>().ToList();
    }

    // Why each memory is refused by either check, empty for one that passes.
    private static async Task<IReadOnlyList<IReadOnlyList<string>>> RefusalsAsync(Ask ask, SilverMaking.Talk talk, Func<ModelPrompt, ModelPrompt> inForce, IReadOnlyList<SilverMaking.Draft> drafts, CancellationToken cancellationToken)
    {
        if (drafts.Count == 0)
            return [];
        string prompt = SilverMaking.LookPrompt(talk, drafts);
        var looks = await Task.WhenAll(new[] { SilverMaking.WhoWhatWhen, SilverMaking.IsItReallySo }
            .Select(look => AskAsync(ask, inForce(look), prompt, text => SilverMaking.ReadVerdicts(text, drafts.Count), cancellationToken))).ConfigureAwait(false);
        return drafts.Select((_, at) => (IReadOnlyList<string>)looks.Where(look => look.ContainsKey(at)).Select(look => look[at]).ToList()).ToList();
    }

    // One call's reply as it is read. One that can't be read twice is `unread` where the caller can go on without it.
    private static async Task<TReply> AskAsync<TReply>(Ask ask, ModelPrompt instruction, string prompt, Func<string, TReply?> read, CancellationToken cancellationToken, TReply? unread = null) where TReply : class
    {
        string error = string.Empty;
        for (int attempt = 0; attempt < TriesPerCall; attempt++)
        {
            (string text, error) = await ask(instruction, prompt, cancellationToken).ConfigureAwait(false);
            if (error.Length == 0 && read(text) is { } reply)
                return reply;
        }
        return error.Length == 0 && unread is not null ? unread : throw new StepFailed(instruction.Name, error.Length > 0 ? $"did not answer: {error}" : "gave an answer that could not be read");
    }
}
