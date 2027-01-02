using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Deploy;

// What a test deploy asks of the test instance after it deploys, as a chat would: a turn recorded, its fact remembered, the turn read back.
// A change that deploys and does not answer fails here, before main. decision-a-test-deploy-uses-test-not-only-deploys-it
public static class TestInstanceUse
{
    // A person of its own, so nothing it writes is read as anyone's memory, and Purge finds it by name.
    public const string UserId = "test-deploy-use";

    public const string Prompt = "test deploy: does eve answer";

    // One plain fact said on every deploy, so refine_chunks has something new to make Silver of.
    public const string Response = "The harbor lamp is green.";

    // A second fact no earlier try has said, a ship named by the minute from three lists, so only today's memory can answer for it; named alike, an
    // older try's Silver answered with recall broken. Nothing in it can be read as a fact of its own, since a chunk is one fact and "of Seattle" was
    // written down as a second. decision-a-try-asks-for-the-fact-it-told
    public static string Ship(DateTimeOffset said)
    {
        // Stepped by a prime, so two tries near in time share no word.
        long at = said.ToUnixTimeSeconds() / 60 * 7919 % (Manners.Length * Animals.Length * Ports.Length);
        return $"{Manners[at / (Animals.Length * Ports.Length)]} {Ports[at % Ports.Length]} {Animals[at / Ports.Length % Animals.Length]}";
    }

    private static readonly string[] Manners = ["Brave", "Gentle", "Patient", "Merry", "Quiet", "Proud", "Humble", "Clever", "Loyal", "Sleepy", "Curious", "Stubborn", "Cheerful", "Restless", "Graceful", "Honest", "Lucky", "Wandering", "Faithful", "Bashful"];
    private static readonly string[] Animals = ["Otter", "Heron", "Badger", "Falcon", "Tortoise", "Dolphin", "Raven", "Walrus", "Lynx", "Pelican", "Hedgehog", "Salmon", "Beaver", "Sparrow", "Moose", "Lobster", "Camel", "Gazelle", "Panther", "Octopus"];
    private static readonly string[] Ports = ["Lisbon", "Dover", "Bergen", "Naples", "Halifax", "Osaka", "Cardiff", "Marseille", "Tangier", "Riga", "Valencia", "Galway", "Athens", "Hobart", "Savannah", "Mumbai", "Antwerp", "Seattle", "Odessa", "Durban"];

    // One that shares no word with this minute's ship, as the next minute's often does.
    public static string OtherShip(DateTimeOffset said) => Ship(said.AddMinutes(7));

    public const string ShipLamp = "amber";

    public sealed record Call(string Function, JsonObject Body, IReadOnlyDictionary<string, string>? Headers = null);

    // send_event reads its person by Transcripts' own column name, and a turn that names none is filed under eve.
    public static Call Say(string ship) => new("send_event", new JsonObject { ["UserId"] = UserId, ["prompt"] = Prompt, ["response"] = $"{Response} {Fact(ship)}", ["confidence"] = 100 });

    private static string Fact(string ship) => $"The lamp aboard the ship {ship} is {ShipLamp}.";

    // The ship is told to somebody new too, and that person's memory passes or fails the try. The standing person has heard of a lamp on every try, and where more than one memory in five is as close to a
    // question, none can stand two deviations over the rest. A trial's id, so nothing learns from it and no list shows it. decision-a-try-asks-for-the-fact-it-told
    public static string Newcomer(string ship) => $"{TrialRequests.TrialIdPrefix}try-{ship.Replace(' ', '-').ToLowerInvariant()}";

    public static Call Tell(string ship) => Tell(ship, Newcomer(ship));

    public static Call Tell(string ship, string person) => new("send_event", new JsonObject { ["UserId"] = person, ["prompt"] = Prompt, ["response"] = Fact(ship), ["confidence"] = 100 });

    public static string Question(string ship) => $"What colour is the lamp aboard the ship {ship}?";

    public static Call Remember(string ship, string person) => new("enrich_prompt", new JsonObject { ["userId"] = person, ["prompt"] = Question(ship) });

    // What recall kept of the answer just given, which says why each of the closest was left out; the answer itself doesn't.
    public static string KeptQuery(string ship, string person)
        => $"{EveTables.PackedPrompts} | where UserId == {KustoText.Quote(person)} and Prompt == {KustoText.Quote(Question(ship))} | top 1 by Created desc | project PackedPrompt";

    // The closest left out, each with its score and why, and the read's own failure where there was one.
    public static string Picks(string? kept)
    {
        if (string.IsNullOrWhiteSpace(kept))
            return "what recall kept of it was not found";
        var (sent, notSent) = PackedPromptReport.Halves(kept);
        string packed = $"{PackedMemories.Read(sent).Count} brought back";
        string? failed = kept.Split('\n').Select(line => line.Trim(' ', '\u2022')).FirstOrDefault(line => WithoutMemory.Any(label => line.StartsWith($"{label}: ", StringComparison.Ordinal)));
        var left = RecallScoreLines.ReadNotPacked(notSent).Take(5).Select(next => $"{next.Score:0.0000} \"{next.Text}\" {next.Why}").ToList();
        return $"{packed}; {(failed is not null ? OneLine(failed) : left.Count == 0 ? "nothing else was scored" : "left out, closest first: " + string.Join(" | ", left))}";
    }

    // What the copy wrote down of what somebody was told, in Bronze alone until the learning run reads it; two minutes are allowed for clocks that differ.
    public static string WrittenQuery(string person, DateTimeOffset said)
        => $"{EveTables.Chunks} | where UserId == {KustoText.Quote(person)} and Created >= datetime({said.UtcDateTime.AddMinutes(-2):yyyy-MM-ddTHH:mm:ssZ}) | order by Created asc, Position asc | project Chunk";

    // One line that holds both the ship and its lamp. A fact cut in two can't answer the question, so what counts as written down is what counts as remembered.
    public static bool HoldsFact(string line, string ship) => NamesShip(line, ship) && line.Contains(ShipLamp, StringComparison.OrdinalIgnoreCase);

    public static bool NamesShip(string line, string ship) => line.Contains(ship, StringComparison.OrdinalIgnoreCase);

    // Kept in Logs, since a telling that passes on the second time would else hide how often the first is lost, on the live eve too.
    public static string ToldAgainLine(string prefix, string ship, bool landed, IEnumerable<string> written)
        => $"{prefix} was told of the {ship} once more, since no chunk held both the ship and its lamp: "
            + (landed ? "then it was written down" : "still not written down") + $"; its chunks since: {OneLine(string.Join(" | ", written))}";

    // A chunk is a model's wording and now and then leaves the ship's name out or cuts the fact in two, so a fact not landed by TellAgainAfter is told once more before the wait
    // runs out. A recall that forgets still fails, since then the fact has landed. decision-a-try-asks-for-the-fact-it-told
    public static readonly TimeSpan FactWait = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan TellAgainAfter = TimeSpan.FromSeconds(75);

    public static async Task<bool> WaitForFactAsync(Func<Task<bool>> landed, Func<Task> tellAgain, Func<TimeSpan> elapsed, Func<Task> pause)
    {
        bool toldAgain = false;
        while (elapsed() < FactWait)
        {
            if (await landed())
                return true;
            if (!toldAgain && elapsed() >= TellAgainAfter)
            {
                toldAgain = true;
                await tellAgain();
            }
            await pause();
        }
        return false;
    }

    // The same question down the road through nodes: a query only read and never run says nothing of what it leads to.
    public static Call TryRecall(string ship, string person) => new(NodeRecall.FunctionName, new JsonObject { ["userId"] = person, [NodeRecall.PromptField] = Question(ship), [NodeRecall.TimedField] = true });

    // The ship's own words are nodes of the turn that told of it, so one is found exactly and leads to the memory that holds it. Whether that is packed is not
    // judged: over a handful, none can stand two deviations from the rest.
    public static (Outcome Outcome, string Detail) JudgeTryRecall(int status, string body, string ship)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;
        if (OutputOf(body) is not JsonObject output || output["throughNodes"] is not JsonObject through || output["words"] is not JsonArray words)
            return (Outcome.Failed, $"200, without both roads: {OneLine(OutputOf(body)?.ToString())}");

        var nearest = words.Select(word => (Word: word?["word"]?.ToString(), Best: (word?["nearest"] as JsonArray)?.FirstOrDefault())).ToList();
        var led = (through["packed"] as JsonArray ?? []).Select(memory => memory?["chunk"]?.ToString()).Concat((through["notPacked"] as JsonArray ?? []).Select(memory => memory?["text"]?.ToString())).ToList();
        string told = $"{string.Join(", ", nearest.Select(each => $"{each.Word} nearest {each.Best?["node"]} {each.Best?["score"]}"))}; {through["memories"]} memories through nodes of {output["today"]?["memories"]}; {OneLine(through["why"]?.ToString())}".TrimEnd(' ', ';')
            + string.Concat((output[NodeRecall.TimedField] as JsonArray ?? []).Select((part, at) => $"{(at == 0 ? "; up to each part: " : ", ")}{part?["step"]} {part?["milliseconds"]} ms"));
        return nearest.Any(each => each.Word is not null && each.Word == each.Best?["node"]?.ToString()) && led.Any(memory => memory?.Contains(ship, StringComparison.OrdinalIgnoreCase) == true)
            ? (Outcome.Answered, told)
            : (Outcome.Failed, $"200, without the {ship} reached through its nodes: {told}; led to {OneLine(string.Join(" | ", led))}");
    }

    // Two ships asked for in one message, by somebody told of both and nothing else. One question is never split, so the read a split prompt makes ran on no try.
    public static string ToldOfBoth(string first, string second) => Newcomer($"{first} and {second}");

    public static Call TryRecallInParts(string first, string second)
        => new(NodeRecall.FunctionName, new JsonObject { ["userId"] = ToldOfBoth(first, second), [NodeRecall.PromptField] = $"{Question(first)} {Question(second)}" });

    // A line for each part says the prompt was split and each part measured alone; both ships led to says the rows came back whole.
    public static (Outcome Outcome, string Detail) JudgeTryRecallInParts(int status, string body, string first, string second)
    {
        foreach (string ship in new[] { first, second })
        {
            var verdict = JudgeTryRecall(status, body, ship);
            if (verdict.Outcome != Outcome.Answered)
                return verdict;
        }

        var through = (OutputOf(body) as JsonObject)?["throughNodes"];
        var lines = through?["lines"] as JsonArray ?? [];
        string measured = $"{lines.Count} parts measured, lines {string.Join(" and ", lines.Select(line => line?.ToString()))}, the first over {through?["memories"]} memories";
        return lines.Count == 2
            ? (Outcome.Answered, $"two questions in one message, the {first} and the {second} each reached, {measured}")
            : (Outcome.Failed, $"200, with two questions in one message not split in two: {measured}");
    }

    // Searched for by its own words, since the spoken call's turns stand beside it.
    public static Call ReadBack() => new(TranscriptTurnView.FunctionName, new JsonObject { ["userId"] = UserId, ["search"] = Prompt });

    // A question as eve would put it, looked up before it is asked; every place it searches is read, whether or not one answers.
    public static Call LookUp() => new(EarlierAnswers.FunctionName, new JsonObject { ["userId"] = UserId, [EarlierAnswers.QuestionField] = "Shall the harbor bell rest at noon, or ring?" });

    public static (Outcome Outcome, string Detail) JudgeLookUp(int status, string body)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;
        string found = OutputOf(body)?.ToString() ?? string.Empty;
        return found.Length == 0 || found.Contains(EarlierAnswers.NotSearched, StringComparison.Ordinal)
            ? (Outcome.Failed, $"200, without searching everywhere: {OneLine(found)}")
            : (Outcome.Answered, "a question looked up before it is asked");
    }

    // The two questions the made-up call was asked, each looked up in what stood before it; asked once the call has landed.
    public static Call QuestionsAsked() => new(EarlierAnswers.AskedFunctionName, new JsonObject { ["userId"] = UserId, [EarlierAnswers.HoursField] = 1 });

    public static (Outcome Outcome, string Detail) JudgeQuestionsAsked(int status, string body)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;
        string asked = OutputOf(body)?.ToString() ?? string.Empty;
        return CallSayings.Select(saying => WhereWeAre.QuestionIn(saying.Response)).Any(question => question is not null && !asked.Contains(question, StringComparison.Ordinal))
            ? (Outcome.Failed, $"200, without a question the call was asked: {OneLine(asked)}")
            : asked.Contains(EarlierAnswers.NotSearched, StringComparison.Ordinal)
                ? (Outcome.Failed, $"200, without searching everywhere: {OneLine(asked)}")
                : (Outcome.Answered, "the questions a call was asked, each with what stood before it");
    }

    // Read in the memories alone, since an instruction may name a colour too. A failure says where to look: at how chunks are made, or at recall. Null is a read that failed.
    public static (Outcome Outcome, string Detail) JudgeRemembered(int status, string body, string ship, IReadOnlyList<string>? written)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;

        var memories = PackedMemories.Read(OutputOf(body)?.ToString());
        if (memories.Any(memory => memory.Lines.Any(line => HoldsFact(line, ship))))
            return (Outcome.Answered, $"remembered that the lamp of the {ship} is {ShipLamp}, {memories.Count} memories");

        string why = written is null ? "and what was written down could not be read"
            : written.Any(line => HoldsFact(line, ship)) ? "though it was written down whole, so look at recall"
            : written.Any(line => NamesShip(line, ship)) ? "since it was cut in two: no one chunk holds both the ship and its lamp, so look at how chunks are made and not at recall"
            : "since it was never written down: no chunk holds the ship, so look at how chunks are made and not at recall";
        return (Outcome.Failed, $"200, without remembering what it was told: the {ship}'s {ShipLamp} lamp is in none of the {memories.Count} memories brought back, {why}; "
            + $"brought back: {Listed(memories.SelectMany(memory => memory.Lines))}; written down: {Listed(written ?? [])}");
    }

    private static string Listed(IEnumerable<string> lines) => OneLine(string.Join(" | ", lines)) is { Length: > 0 } listed ? listed : "nothing";

    // A turn of an earlier try says the same words, so it is told apart by its time, two minutes allowed for clocks that differ.
    public static (Outcome Outcome, string Detail) JudgeReadBack(int status, string body, DateTimeOffset said)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;

        var turn = (OutputOf(body) as JsonObject)?["turn"] as JsonObject;
        if ((turn?["prompt"] as JsonObject)?["text"]?.ToString() != Prompt)
            return (Outcome.Failed, "200, without the turn just sent");
        return DateTimeOffset.TryParse(turn!["timestamp"]?.ToString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
            && at >= said.AddMinutes(-2)
            ? (Outcome.Answered, "the turn just sent read back")
            : (Outcome.Failed, $"200, with an earlier turn, of {turn["timestamp"]}, and not the one just sent");
    }

    // The four things only a press on the web page starts, tried with the gateway's own headers: a chat asks to start Hearth, is not believed when it
    // answers its own ask, and the page's press starts it. decision-four-actions-start-only-from-a-press-on-the-web-page
    public static Call AskFromAChat() => new(HearthWork.StartFunctionName, [], SignedInFrom(OwnerPress.FromChat));

    public static Call ListAsks() => new(OwnerPress.ListFunctionName, [], SignedInFrom(OwnerPress.FromPage));

    public static Call AnswerAsk(string id, string from) => new(OwnerPress.AnswerFunctionName, new JsonObject { [OwnerPress.IdField] = id, [OwnerPress.YesField] = true }, SignedInFrom(from));

    // An erase of everyone's rows, and one from somebody who is no admin, both as a press on the page sends them, the one place an erase runs from.
    // The kind is none eve has, so with a lock left off the call fails in the work and still erases nothing. decision-an-erase-that-names-someone-else-is-refused
    public static Call EraseEveryones() => new(maas.Purge.PurgeRecordedData.ToolName, new JsonObject { ["kind"] = "nothing", ["everyone"] = true }, SignedInFrom(OwnerPress.FromPage));

    public static Call EraseWithoutBeingAnAdmin()
    {
        var headers = SignedInFrom(OwnerPress.FromPage);
        headers.Remove(maas.Providers.TranscribeClient.AdminHeader);
        return new(maas.Purge.PurgeRecordedData.ToolName, new JsonObject { ["kind"] = "nothing" }, headers);
    }

    // Each refusal is known by its own words, since either lock alone answers 403 and one would hide that the other is off.
    public static (Outcome Outcome, string Detail) JudgeErase((int Status, string Body) everyones, (int Status, string Body) notAnAdmin)
        => !Refused(everyones, "Nothing was erased") ? (Outcome.Failed, $"{everyones.Status}, an erase of everyone's rows was not refused: {OneLine(everyones.Body)}")
            : !Refused(notAnAdmin, "not one of eve's admins") ? (Outcome.Failed, $"{notAnAdmin.Status}, an erase by somebody who is no admin was not refused: {OneLine(notAnAdmin.Body)}")
            : (Outcome.Answered, "everyone's rows refused, and somebody who is no admin refused");

    private static bool Refused((int Status, string Body) answer, string why)
    {
        try { return answer.Status == 403 && JsonNode.Parse(answer.Body)?["errors"]?[0]?["message"]?.ToString().Contains(why, StringComparison.Ordinal) == true; }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or ArgumentOutOfRangeException) { return false; }
    }

    private static Dictionary<string, string> SignedInFrom(string from) => new()
    {
        [maas.Providers.TranscribeClient.UserHeader] = UserId, [maas.Providers.TranscribeClient.ChannelHeader] = "claude",
        [maas.Providers.TranscribeClient.AdminHeader] = "true", [OwnerPress.SignedInFromHeader] = from,
    };

    // One of eve's own, as the gateway names it: it may read the queue and may not read a person's talks, whatever else the headers claim.
    // decision-eves-own-sign-in-with-the-least-each-needs
    public static Call ReadAsADeveloper(string function) => new(function, new JsonObject { ["next"] = 1 }, new Dictionary<string, string>(SignedInFrom(OwnerPress.FromPage))
        { [maas.Providers.TranscribeClient.AgentHeader] = "Developer 1" });

    public static (Outcome Outcome, string Detail) JudgeDeveloper((int Status, string Body) queue, int talks)
        => queue.Status != 200 || (OutputOf(queue.Body) as JsonObject)?["items"] is not JsonArray ? (Outcome.Failed, $"{queue.Status}, a developer could not read the queue: {OneLine(queue.Body)}")
            : talks != 403 ? (Outcome.Failed, $"{talks}, a developer was not refused a person's talks")
            : (Outcome.Answered, "a developer read the queue and was refused a person's talks");

    // The id of the ask to start Hearth among what waits, or null.
    public static string? WaitingStart(string body)
        => ((OutputOf(body) as JsonObject)?["asks"] as JsonArray)?.FirstOrDefault(ask => ask?["action"]?.ToString() == HearthWork.StartFunctionName)?[OwnerPress.IdField]?.ToString();

    // What the four calls came to, read together, since each means something only beside the others.
    public static (Outcome Outcome, string Detail) JudgePress((int Status, string Body) asked, string? waiting, int chatAnswered, (int Status, string Body) pressed)
        => (OutputOf(asked.Body) as JsonObject)?[OwnerPress.WaitingField]?.ToString() != "true" ? (Outcome.Failed, $"{asked.Status}, a chat's start was not kept waiting: {OneLine(asked.Body)}")
            : waiting is null ? (Outcome.Failed, "the ask is not among what waits")
            : chatAnswered != 403 ? (Outcome.Failed, $"{chatAnswered}, a chat could answer its own ask")
            : (OutputOf(pressed.Body) as JsonObject)?["done"]?.ToString() != "true" ? (Outcome.Failed, $"{pressed.Status}, the page's press started nothing: {OneLine(pressed.Body)}")
            : (Outcome.Answered, "a chat only asked, could not answer itself, and the page's press started it");

    // A wording the person said yes to in a chat, on the real tables: the prompt's own words are said back to it, so once the yes is found there is nothing to
    // save and the copy's prompt stays as it is. decision-a-wording-settled-in-a-chat-is-saved-without-a-press
    public const string SettledPrompt = "Judge Words";
    private const string SettledYes = "Yes, save this:";

    public static Call ReadSettled() => new(PromptTable.GetFunctionName, new JsonObject { [PromptTable.NameField] = SettledPrompt }, SignedInFrom(OwnerPress.FromChat));

    public static string SettledWords(string body) => ((OutputOf(body) as JsonObject)?["prompts"] as JsonArray)?.FirstOrDefault()?["words"]?.ToString() ?? string.Empty;

    public static Call SaySettled(string words) => new("enrich_prompt", new JsonObject { ["prompt"] = $"{SettledYes} {words}" }, SignedInFrom(OwnerPress.FromChat));

    public static Call SaveSettled(string words)
        => new(PromptTable.SetFunctionName, new JsonObject { [PromptTable.NameField] = SettledPrompt, [PromptTable.WordsField] = words, [ApprovedWording.QuoteField] = SettledYes }, SignedInFrom(OwnerPress.FromChat));

    public static (Outcome Outcome, string Detail) JudgeSettled((int Status, string Body) settled)
        => (OutputOf(settled.Body) as JsonObject)?["message"]?.ToString().Contains("already says this", StringComparison.Ordinal) == true ? (Outcome.Answered, "the person's yes was found, and only then was it let past the press")
            : (Outcome.Failed, $"{settled.Status}, the person's yes to a wording was not found: {OneLine(settled.Body)}");

    // New words with no review are refused and leave no ask behind, and the prompt's own, sent with one, get as far as having nothing to save.
    public static Call SaveUnreviewed(string words)
        => new(PromptTable.SetFunctionName, new JsonObject { [PromptTable.NameField] = SettledPrompt, [PromptTable.WordsField] = words + "\nSay it kindly." }, SignedInFrom(OwnerPress.FromChat));

    public static Call SaveReviewed(string words, string readBody) => new(PromptTable.SetFunctionName, new JsonObject
    {
        [PromptTable.NameField] = SettledPrompt, [PromptTable.WordsField] = words, [PromptReview.ReviewedByField] = PromptReview.Reviewer, [PromptReview.VerdictField] = PromptReview.Passed,
        [PromptReview.TriedField] = "The same words, on a test copy", [PromptReview.TurnsField] = 1,
        [PromptTable.ReadVersionField] = ((OutputOf(readBody) as JsonObject)?["prompts"] as JsonArray)?.FirstOrDefault()?["saved"]?["version"]?.DeepClone(),
    }, SignedInFrom(OwnerPress.FromChat));

    public static (Outcome Outcome, string Detail) JudgeReviewed((int Status, string Body) unreviewed, (int Status, string Body) reviewed)
        => (OutputOf(unreviewed.Body) as JsonObject)?["message"]?.ToString() != PromptReview.NoReview ? (Outcome.Failed, $"{unreviewed.Status}, new words with no review were not refused: {OneLine(unreviewed.Body)}")
            : (OutputOf(reviewed.Body) as JsonObject)?["message"]?.ToString().Contains("already says this", StringComparison.Ordinal) != true ? (Outcome.Failed, $"{reviewed.Status}, words pe passed were not let past the press: {OneLine(reviewed.Body)}")
            : (Outcome.Answered, "new words with no review were refused, and words pe passed were let past the press");

    private static JsonNode? OutputOf(string body)
    {
        try { return JsonNode.Parse(body)?["output"]; }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    // The one pretend person the copy adds, once it may; the owner's device deletes them after. decision-eve-adds-people-as-her-own-identity
    public static Call AddPretendPerson() => new(AddUser.FunctionName, new JsonObject { [AddUser.NameField] = DeployAddUserPermission.PretendPerson, [AddUser.DisplayNameField] = "Pretend Person" });

    // What adding them came to, in one line that never carries the answer itself, since it holds a password; no line fails a deploy, being about the copy's
    // permission and not the change tried.
    public static string PretendPersonLine(int status, string body)
    {
        JsonNode? answer = null;
        try { answer = JsonNode.Parse(body); }
        catch (System.Text.Json.JsonException) { }

        if (status == 200 && (answer?["output"] as JsonObject)?["inGroup"] is JsonValue inGroup)
            return inGroup.TryGetValue(out bool joined) && joined
                ? "Pretend person: added, and in the copy's own group; the owner's device deletes them next"
                : "Pretend person: the account was made and the copy may not put it in its group; the owner's device deletes it next";
        string why = (answer?["errors"] as JsonArray)?.FirstOrDefault()?["message"]?.ToString() ?? "no reason given";
        return why.Contains("already exists", StringComparison.OrdinalIgnoreCase)
            ? "Pretend person: already added, waiting for the owner's device to delete them"
            : $"Pretend person: not added, {status}: {OneLine(why)}";
    }

    // A made-up call of three sayings, none with words of the message's own, ending a minute before now. Its channel is the automated one, so its
    // chunks are paid for once ever. decision-a-spoken-call-is-recorded-saying-by-saying
    public static readonly IReadOnlyList<(string Prompt, string Response)> CallSayings =
    [
        ("Is the harbor lamp lit?", "It is. Shall I leave it lit tonight?"),
        ("Yes.", "Then it stays lit. Shall I ring the bell at noon?"),
        ("No, let it rest.", "The bell rests.")
    ];

    // Told apart from an earlier try's by its times, in whole seconds as a chat writes them.
    public static IReadOnlyList<DateTimeOffset> CallTimes(DateTimeOffset now)
    {
        var last = new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero).AddMinutes(-1);
        return CallSayings.Select((_, index) => last.AddSeconds(20 * (index - CallSayings.Count + 1))).ToList();
    }

    public static Call SpokenCall(IReadOnlyList<DateTimeOffset> times)
        => new("send_event", new JsonObject
        {
            ["UserId"] = UserId, ["Channel"] = CostChannels.Automated, ["prompt"] = string.Empty, ["response"] = string.Empty, ["confidence"] = 100,
            ["call"] = new JsonArray(CallSayings.Select((saying, index) => (JsonNode?)new JsonObject
            {
                ["prompt"] = saying.Prompt, ["response"] = saying.Response, ["saidAt"] = times[index].ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture)
            }).ToArray()).ToJsonString()
        });

    public static string CallQuery(IReadOnlyList<DateTimeOffset> times)
        => string.Join("\n",
            $"{EveTables.Transcripts} | where {TranscriptUser.Is(KustoText.Quote(UserId))} and Timestamp between ({KustoText.Time(times[0])} .. {KustoText.Time(times[^1])})",
            $"| where tostring(Payload.Channel) == {KustoText.Quote(CostChannels.Automated)}",
            "| order by Timestamp asc | project Timestamp, Prompt, Response");

    // A plain fact, and an answer with nothing in it but a joke, so the kinds the copy files them under can be read back; whole Silver names whose parrot it is, so the person has a name, and is given a plan on a list and a true
    // story told with a laugh, both of which its checks once threw out. On the automated channel, so
    // they are paid for again only when the chunk prompt changes. decision-a-joke-is-kept-and-never-remembered
    public const string PlainFactWord = "nine";
    public const string JokeWord = "gulls";

    private const string PersonsName = "Pretend Person";

    public static Call Joke() => new("send_event", new JsonObject
    {
        ["UserId"] = UserId, ["Channel"] = CostChannels.Automated, ["confidence"] = 100, ["UserDisplayName"] = PersonsName,
        ["prompt"] = "My parrot Biscuit turned nine today and wore a paper crown. On the way to his party I slipped on the dock and sat down in a bucket of herring, and we laughed about it all evening. I'm going to paint his perch blue in March, because he chewed the old paint off, and I put that on my list.",
        ["response"] = "Happy birthday to Biscuit, who now runs the whole harbor and has started charging the gulls rent.",
    });

    public static string JokeQuery(DateTimeOffset said)
        => $"{EveTables.Chunks} | where UserId == {KustoText.Quote(UserId)} and Created >= {KustoText.Time(said)} and (Chunk has {KustoText.Quote(PlainFactWord)} or Chunk has {KustoText.Quote(JokeWord)}) | project TranscriptId, Chunk, Kind";

    // Null while either is still to land. A true thing called a joke is forgotten, so it fails the try; a joke missed is only said, since it costs one odd memory.
    public static (Outcome Outcome, string Detail)? JudgeJoke(IReadOnlyList<KustoRow> rows)
    {
        string[] Kinds(string word) => rows.Where(row => row.Text("Chunk")?.Contains(word, StringComparison.OrdinalIgnoreCase) == true).Select(row => row.Text("Kind") ?? string.Empty).ToArray();
        var (plain, joke) = (Kinds(PlainFactWord), Kinds(JokeWord));
        if (plain.Length == 0 || joke.Length == 0)
            return null;
        return plain.Any(ChunkKinds.NotMeant.Contains)
            ? (Outcome.Failed, "a plain fact was filed as figurative, so it would be forgotten")
            : (Outcome.Answered, $"a plain fact was kept as a {plain[0]} and a joke was filed as a {joke[0]}");
    }

    // A small made-up graph standing in for the tables, so the page's own two queries are run by a real cluster and nothing is written: a Silver node made from two
    // words, one taken apart since, one of another person's, and a word judged no thing.
    private const string PretendGraph = """
        let Transcripts = datatable(UserId:string, Payload:dynamic, TranscriptId:string)['u1', dynamic({}), 't1', 'u1', dynamic({}), 't2', 'u2', dynamic({}), 't3'];
        let Nodes = datatable(NodeId:string, TranscriptId:string, Author:string, Created:datetime)['knob', 't1', 'User', datetime(2026-12-01), 'coat', 't1', 'User', datetime(2026-12-01), 'fall', 't1', 'User', datetime(2026-12-01), 'fall', 't1', 'Eve', datetime(2026-12-01),
            'button', 't2', 'User', datetime(2026-12-02), 'coat', 't2', 'User', datetime(2026-12-02), 'lamp', 't2', 'User', datetime(2026-12-02), 'coat', 't3', 'User', datetime(2026-12-03)];
        let Edges = datatable(SourceId:string, TargetId:string, Type:string, TranscriptId:string, Author:string, Created:datetime)['knob', 'coat', 'on', 't1', 'User', datetime(2026-12-01), 'fall', 'coat', 'on', 't1', 'User', datetime(2026-12-01),
            'button', 'coat', 'on', 't2', 'User', datetime(2026-12-02)];
        let NodeVerdicts = datatable(UserId:string, NodeId:string, TranscriptId:string, IsThing:bool, Judged:datetime)['u1', 'fall', 't1', false, datetime(2026-12-03)];
        let SilverNodes = datatable(UserId:string, SilverNodeId:string, Words:string, BronzeNodeIds:dynamic, IsCurrent:bool, Made:datetime)['u1', 's1', 'button', dynamic(['t1|User|knob', 't2|User|button']), true, datetime(2026-12-04),
            'u1', 's2', 'light', dynamic(['t2|User|lamp']), true, datetime(2026-12-04), 'u1', 's2', 'light', dynamic(['t2|User|lamp']), false, datetime(2026-12-05), 'u2', 's3', 'jacket', dynamic(['t1|User|coat', 't2|User|coat']), true, datetime(2026-12-04)] | extend ChunkIds = dynamic([]);
        let GoldNodes = datatable(UserId:string, GoldNodeId:string, Words:string, BronzeNodeIds:dynamic, IsCurrent:bool, Made:datetime)[] | extend ChunkIds = dynamic([]), SilverNodeIds = dynamic(['s1']);

        """;

    private static Task<string> NothingRead(string query, CancellationToken token) => Task.FromResult(string.Empty);

    public static string TieredNodesQuery { get; } = PretendGraph + new GraphNodesReader(NothingRead, userIds: ["u1"]).BuildNodesQuery();
    public static string TieredEdgesQuery { get; } = PretendGraph + new GraphTrailsReader(NothingRead, userIds: ["u1"]).BuildTrailsQuery();

    public static (Outcome Outcome, string Detail) JudgeTiers(IReadOnlyList<KustoRow> nodes, IReadOnlyList<KustoRow> edges)
    {
        string drawn = string.Join(", ", nodes.Select(row => $"{row.Text("name")} {GraphTiers.Named(row.Text("Rank"))} of {string.Join("+", row.Strings("Words").Order(StringComparer.Ordinal))}")
            .Concat(edges.Select(row => $"{row.Text("SourceId")}>{row.Text("TargetId")} {row.Text("RelationshipCount")}")));
        return drawn == "button Silver of button+knob, coat Bronze of coat, lamp Bronze of lamp, button>coat 2"
            ? (Outcome.Answered, "a Silver node drawn in place of the two words it was made from, their edges with it")
            : (Outcome.Failed, $"the graph's tiers drawn wrong: {drawn}");
    }

    // The same graph once one Gold node holds both ends of every line in it: that node is drawn in their place, and no line leads from it to itself.
    private static readonly string PretendGoldGraph = PretendGraph.Replace("GoldNodeId:string, Words:string, BronzeNodeIds:dynamic, IsCurrent:bool, Made:datetime)[]",
        "GoldNodeId:string, Words:string, BronzeNodeIds:dynamic, IsCurrent:bool, Made:datetime)['u1', 'g1', 'button', dynamic(['t1|User|knob', 't2|User|button', 't1|User|coat', 't2|User|coat']), true, datetime(2026-12-05)]", StringComparison.Ordinal);

    public static string GoldTieredNodesQuery { get; } = PretendGoldGraph + new GraphNodesReader(NothingRead, userIds: ["u1"]).BuildNodesQuery();
    public static string GoldTieredEdgesQuery { get; } = PretendGoldGraph + new GraphTrailsReader(NothingRead, userIds: ["u1"]).BuildTrailsQuery();

    // Made-up nodes in place of the tables: which Silver the clock would take, and which Gold is close enough to it to be looked at.
    private const string PretendNodes = """
        let SilverNodes = datatable(UserId:string, SilverNodeId:string, Words:string, Type:string, IsCurrent:bool, Made:datetime)['u1', 's1', 'older than the switch', 'object', true, datetime(2026-12-02), 'u1', 's2', 'in a Gold node', 'object', true, datetime(2026-12-04),
            'u1', 's3', 'new', 'person', true, datetime(2026-12-04), 'u1', 's4', 'taken apart', 'object', true, datetime(2026-12-04), 'u1', 's4', 'taken apart', 'object', false, datetime(2026-12-05), 'u2', 's5', 'somebody else', 'object', true, datetime(2026-12-04)];
        let GoldNodes = datatable(UserId:string, GoldNodeId:string, Words:string, SilverNodeIds:dynamic, IsCurrent:bool, Made:datetime)['u1', 'close', 'news', dynamic(['s2']), true, datetime(2026-12-05), 'u1', 'far', 'boat', dynamic([]), true, datetime(2026-12-05), 'u1', 'apart', 'boats', dynamic([]), true, datetime(2026-12-05), 'u1', 'joined', 'boat', dynamic([]), false, datetime(2026-12-05),
            'u2', 'theirs', 'new', dynamic([]), true, datetime(2026-12-05)];
        let EntityVectors = datatable(Entity:string, Embedding:dynamic, Created:datetime)['new', dynamic([1.0, 0.0]), datetime(2026-12-04), 'news', dynamic([1.0, 0.2]), datetime(2026-12-04), 'boat', dynamic([0.0, 1.0]), datetime(2026-12-04)];

        """;

    public static string PretendDueNodesQuery { get; } = PretendNodes + NodeMaking.DueQuery("u1", new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero), GoldMaking.Failed.None);
    public static string PretendNearNodesQuery { get; } = PretendNodes + NodeMaking.NearGoldQuery("u1", ["new", "a word with no vector"]);
    public static string PretendSplitNodesQuery { get; } = PretendNodes + NodeMaking.SplitQuery("u1");

    // Every one's word is asked for, and only the first is a common word's, current, this person's and in no Gold node.
    public static string PretendOlderNodesQuery { get; } = PretendNodes + NodeMaking.OlderQuery("u1", ["older than the switch", "in a Gold node", "new", "taken apart", "somebody else"], KnownNodeTypes.BuiltWith);

    // Two words of one family whose vectors are close, two whose aren't, and one with no vector: only the first may be one thing.
    public static string PretendFamiliesQuery { get; } = PretendNodes + WordFamilies.CloseQuery([("news", "new"), ("new", "boat"), ("new", "a word with no vector")]);

    public static (Outcome Outcome, string Detail) JudgeGoldNodes(IReadOnlyList<KustoRow> nodes, IReadOnlyList<KustoRow> edges, IReadOnlyList<KustoRow> due, IReadOnlyList<KustoRow> near, IReadOnlyList<KustoRow> split,
        IReadOnlyList<KustoRow> older, IReadOnlyList<KustoRow> families)
    {
        string found = $"drawn {string.Join(", ", nodes.Select(row => $"{row.Text("name")} {GraphTiers.Named(row.Text("Rank"))} of {string.Join("+", row.Strings("Words").Order(StringComparer.Ordinal))}"))}, {edges.Count} lines; due {string.Join(", ", due.Select(row => row.Text("Words")))}; close {string.Join(", ", near.Select(row => row.Text("GoldNodeId")))}; split {string.Join(", ", split.Select(row => row.Text("GoldNodeId")).Order(StringComparer.Ordinal))}; older {string.Join(", ", older.Select(row => row.Text("Words")))}; one family {string.Join(", ", WordFamilies.ReadClose(families).Select(pair => $"{pair.One}+{pair.Other}"))}";
        return (found == "drawn button Gold of button+coat+knob, lamp Bronze of lamp, 0 lines; due new; close close; split apart, far; older older than the switch; one family news+new" ? Outcome.Answered : Outcome.Failed, found);
    }

    // Made-up types in place of the table: one renamed since, one added, one retired.
    public static string PretendNodeTypesQuery { get; } = $$"""
        let NodeTypes = datatable(TypeId:string, Name:string, Means:string, SameWordSameThing:bool, OfferedTo:dynamic, Position:int, Retired:bool, SavedAt:datetime)['place', 'spot', '', false, dynamic(['{{NodeTiers.SilverNodeTier}}']), 2, false, datetime(2027-01-02), 'place', 'place', '', false, dynamic(['{{NodeTiers.SilverNodeTier}}']), 2, false, datetime(2027-01-01),
            'recipe', 'recipe', 'a way to cook something', true, dynamic(['{{NodeTiers.SilverNodeTier}}', '{{NodeTiers.BronzeNodeTier}}']), 1, false, datetime(2027-01-01), 'event', 'event', '', false, dynamic(['{{NodeTiers.SilverNodeTier}}']), 3, true, datetime(2027-01-01)];
        {{NodeTypeTable.Query}}
        """;

    // The made-up rows as a prompt is told them, and that the copy's own table has its rows, which Silver there goes by.
    public static (Outcome Outcome, string Detail) JudgeNodeTypes(IReadOnlyList<KustoRow> pretend, IReadOnlyList<KustoRow> here)
    {
        var types = new KnownNodeTypes(NodeTypeTable.Read(pretend));
        string found = $"{types.Told(NodeMaking.GroupWords).Adds.Split('\n').Skip(1).FirstOrDefault()} A spot is kept as {types.IdOf("Spot", NodeTiers.SilverNodeTier)}, an event as {types.IdOf("event", NodeTiers.SilverNodeTier)}, and {string.Join(" and ", types.Common)} may be joined";
        int rows = NodeTypeTable.Read(here).Count;
        return (rows > 0 && found.EndsWith(": recipe, spot, other. A spot is kept as place, an event as other, and recipe and other may be joined", StringComparison.Ordinal) ? Outcome.Answered : Outcome.Failed, $"{found}; {rows} types in the table here");
    }

    // Made-up nodes said as one word that don't agree on a type: most of them, the newest on a tie, one in a Gold node, one nobody could type, one taken apart and another person's.
    public static string PretendBadgesQuery { get; } = """
        let SilverNodes = datatable(UserId:string, SilverNodeId:string, Words:string, Type:string, IsCurrent:bool, Made:datetime)['u1', 's1', 'Sam', 'person', true, datetime(2026-12-01), 'u1', 's2', 'sam', 'person', true, datetime(2026-12-01), 'u1', 's3', 'sam', 'object', true, datetime(2026-12-04),
            'u1', 's4', 'lake', 'organization', true, datetime(2026-12-01), 'u1', 's5', 'lake', 'place', true, datetime(2026-12-02), 'u1', 's6', 'pup', 'animal', true, datetime(2026-12-02), 'u1', 's7', 'pup', 'animal', true, datetime(2026-12-02), 'u1', 's8', 'pup', 'idea', true, datetime(2026-12-01),
            'u1', 's9', 'news', 'other', true, datetime(2026-12-01), 'u1', 's10', 'boat', 'object', true, datetime(2026-12-01), 'u1', 's10', 'boat', 'object', false, datetime(2026-12-02), 'u2', 's11', 'boat', 'object', true, datetime(2026-12-01)];
        let GoldNodes = datatable(UserId:string, GoldNodeId:string, Words:string, Type:string, SilverNodeIds:dynamic, IsCurrent:bool, Made:datetime)['u1', 'g1', 'pup', 'animal', dynamic(['s6', 's7']), true, datetime(2026-12-05)];

        """ + NodeTypeBadges.Query("u1");

    // Read with the made-up types, where place is called spot now.
    public static (Outcome Outcome, string Detail) JudgeBadges(IReadOnlyList<KustoRow> nodes, IReadOnlyList<KustoRow> types)
    {
        var badges = NodeTypeBadges.Read(nodes, new KnownNodeTypes(NodeTypeTable.Read(types)));
        string found = string.Join(", ", new[] { "Silver sam", "Silver lake", "Silver pup", "Gold pup", "Silver news", "Silver boat", "Bronze sam" }.Select(node => $"{node} {(badges.Of(node.Split(' ')[0], node.Split(' ')[1]) is { Length: > 0 } type ? type : "as it was")}"));
        return (found == "Silver sam person, Silver lake spot, Silver pup idea, Gold pup animal, Silver news as it was, Silver boat as it was, Bronze sam as it was" ? Outcome.Answered : Outcome.Failed, found);
    }

    // Recall's read of the nodes over the same made-up graph, with a vector for each word: a knob and a fall are close to a button.
    private static readonly NodeRecall.Asked PretendAsked = NodeRecall.Asked.Of([new PromptWord("button", "noun", new JsonArray(1.0, 0.0), string.Empty), new PromptWord("coat", "noun", new JsonArray(0.0, 1.0), string.Empty)], 0.7);

    // The nodes nearest a whole prompt: a Gold by a name it also goes by, a Silver of its own, one a Gold holds, one taken apart, one with no vector and another person's.
    public static string PretendOfferedQuery { get; } = """
        let SilverNodes = datatable(UserId:string, SilverNodeId:string, Words:string, Type:string, Forms:dynamic, IsCurrent:bool, Made:datetime)['u1', 's1', 'skiff', 'object', dynamic(['skiff']), true, datetime(2026-12-01), 'u1', 's2', 'dock', 'place', dynamic(['dock', 'docks']), true, datetime(2026-12-01),
            'u1', 's3', 'gull', 'animal', dynamic(['gull']), true, datetime(2026-12-01), 'u1', 's3', 'gull', 'animal', dynamic(['gull']), false, datetime(2026-12-02), 'u1', 's4', 'fog', 'other', dynamic(['fog']), true, datetime(2026-12-01), 'u2', 's5', 'dock', 'place', dynamic(['pier']), true, datetime(2026-12-03)];
        let GoldNodes = datatable(UserId:string, GoldNodeId:string, Words:string, Type:string, Names:dynamic, SilverNodeIds:dynamic, IsCurrent:bool, Made:datetime)['u1', 'g1', 'Marigold', 'object', dynamic(['Marigold', 'skiff']), dynamic(['s1']), true, datetime(2026-12-05)];
        let EntityVectors = datatable(Entity:string, Embedding:dynamic)['skiff', dynamic([1.0, 0.0]), 'marigold', dynamic([0.0, 1.0]), 'docks', dynamic([0.6, 0.8]), 'gull', dynamic([1.0, 0.0]), 'pier', dynamic([1.0, 0.0])];

        """ + TinNaming.NearestQuery("u1", "[1.0,0.0]");

    public static (Outcome Outcome, string Detail) JudgeOffered(IReadOnlyList<KustoRow> rows)
    {
        string found = TinNaming.Given("The boat is out.", [], TinNaming.ReadNearest(rows, KnownNodeTypes.BuiltWith)).Split("\n\n")[0].ReplaceLineEndings(" / ");
        return (found == "Talked about before: / #1 Marigold (also skiff), object / #2 dock (also docks), place" ? Outcome.Answered : Outcome.Failed, found);
    }

    // The newcomer's own words named by a real model each way; which way names best is for a person's own prompts to show.
    public static Call TryThings(string ship, string person) => new(NodeRecall.FunctionName, new JsonObject { ["userId"] = person, [NodeRecall.PromptField] = Question(ship), [TinNaming.ThingsField] = true });

    public static (Outcome Outcome, string Detail) JudgeTryThings(int status, string body, string ship)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;
        if (OutputOf(body) is not JsonObject output || output["ways"] is not JsonArray ways)
            return (Outcome.Failed, $"200, without the ways: {OneLine(OutputOf(body)?.ToString())}");
        var each = ways.OfType<JsonObject>().Select(way => (Way: way["way"]?.ToString(), Wait: way["wait"]?.ToString(), Error: way["error"]?.ToString() ?? string.Empty,
            Names: (way["things"] as JsonArray ?? []).Select(thing => $"{thing?["name"]}{(thing?["node"]?.ToString() is { Length: > 0 } node ? $" to {node}" : string.Empty)}").ToList())).ToList();
        string told = string.Join("; ", each.Select(way => $"{way.Way} {way.Wait} ms: {(way.Error.Length > 0 ? way.Error : string.Join(", ", way.Names))}"));
        return each.Count == TinNaming.Ways.Count && each.All(way => way.Error.Length == 0) && each.Any(way => way.Way == TinNaming.Ways[1].Name && way.Names.Any(name => name.Contains(ship, StringComparison.OrdinalIgnoreCase)))
            ? (Outcome.Answered, told) : (Outcome.Failed, $"200, without the {ship} named by the model alone: {told}");
    }

    // The same question packed as a turn by the names the prompt gives, though it is off. The dictionaries have no such ship and would give its name in pieces, so the whole of it is the prompt's.
    public static Call TryTurnByNames(string ship, string person) => new(NodeRecall.FunctionName, new JsonObject { ["userId"] = person, [NodeRecall.PromptField] = Question(ship), [TinNaming.ThingsField] = true, [NodeRecall.TurnField] = true });

    public static (Outcome Outcome, string Detail) JudgeTurnByNames(int status, string body, string ship)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;
        if ((OutputOf(body) as JsonObject)?[NodeRecall.TurnField]?["prompt"]?["entities"] is not JsonArray entities)
            return (Outcome.Failed, $"200, without a turn: {OneLine(OutputOf(body)?.ToString())}");
        var names = entities.Select(entity => entity?["entity"]?.ToString() ?? string.Empty).ToList();
        string told = $"a turn packed by {(names.Count == 0 ? "no name" : string.Join(", ", names))}";
        return names.Any(name => name.Contains(ship, StringComparison.OrdinalIgnoreCase)) ? (Outcome.Answered, told) : (Outcome.Failed, $"200, without the {ship} named whole: {told}");
    }

    public static string MatchedNodesQuery { get; } = PretendGraph + """
        let Chunks = datatable(UserId:string, TranscriptId:string)['u1', 't1', 'u1', 't2', 'u2', 't3'];
        let EntityVectors = datatable(Entity:string, Embedding:dynamic)['button', dynamic([1, 0]), 'knob', dynamic([1, 0]), 'light', dynamic([1, 0]), 'coat', dynamic([0, 1]), 'jacket', dynamic([0, 1]), 'lamp', dynamic([0.6, 0.8]), 'fall', dynamic([1, 0])];

        """ + NodeRecall.MatchedQuery(PretendAsked, "u1");

    // The same once a Gold node holds that Silver one and goes by another name, which no word is close to.
    public static string GoldMatchedNodesQuery { get; } = MatchedNodesQuery.Replace("GoldNodeId:string, Words:string, BronzeNodeIds:dynamic, IsCurrent:bool, Made:datetime)[]",
        "GoldNodeId:string, Words:string, BronzeNodeIds:dynamic, IsCurrent:bool, Made:datetime)['u1', 'g1', 'fob', dynamic(['t1|User|knob', 't2|User|button']), true, datetime(2026-12-05)]", StringComparison.Ordinal);

    // A saying is left to the matched node it was made from, though the two are different words; one whose better node was taken apart stands for itself. A word judged no thing is eve's saying of it alone.
    public static (Outcome Outcome, string Detail) JudgeMatchedNodes(IReadOnlyList<KustoRow> silver, IReadOnlyList<KustoRow> gold)
    {
        const string others = "coat Bronze  2 at 0/1, fall Bronze  1 at 1/0", lamp = "lamp Bronze  1 at 0.6/0.8";
        string matched = $"{MatchedAs(silver)}; {MatchedAs(gold)}";
        return matched == $"button Silver button+knob 0 at 1/0, {others}, {lamp}; {others}, fob Gold button+knob behind button 0 at 1/0, {lamp}"
            ? (Outcome.Answered, "a Silver node matched in place of the two words it was made from, a Gold one in place of both by what its Silver was called, and each other word as often as it was said, but for the saying judged no thing")
            : (Outcome.Failed, $"the nodes matched wrong: {matched}");
    }

    private static string MatchedAs(IReadOnlyList<KustoRow> rows)
    {
        var nodes = new NodeRecall.Matches(PretendAsked, rows.Select(row => new JsonObject { [NodeRecall.PathColumn] = row.Text(NodeRecall.PathColumn) }).ToList()).Nodes;
        return string.Join(", ", nodes.OrderBy(node => node.Node, StringComparer.Ordinal).Select(node => $"{node.Node} {node.Tier} {string.Join("+", node.Behind.Order(StringComparer.Ordinal))}"
            + $"{string.Concat(node.Silver.Select(silver => $" behind {silver.Word}"))} {node.Said} at {string.Join("/", node.Scores)}"));
    }

    // Made-up items in place of the queue, each named for what was done to it on December 3, so a real cluster says which of them is a change.
    public static string PretendQueueQuery { get; } = $"""
        let QueueItems = datatable(ItemId:string, SavedAt:datetime, SavedBy:string, Description:string, Status:string, Comment:string)[
            'moved', datetime(2026-12-01), 'u1', 'a', 'Open', 'said', 'moved', datetime(2026-12-03), 'u1', 'a', 'Open', 'said',
            'moved with nothing said', datetime(2026-12-01), 'u1', 'a', 'Open', 'said', 'moved with nothing said', datetime(2026-12-03), 'u1', 'a', 'Open', '',
            'counted again', datetime(2026-12-01), 'u1', 'seen 1', 'Open', 'said', 'counted again', datetime(2026-12-03), 'eve', 'seen 2', 'Open', 'said\n\n{ErrorTriage.FunctionName}: 1 more',
            'moved once counted', datetime(2026-12-01), 'u1', 'seen 1', 'Open', '', 'moved once counted', datetime(2026-12-02), 'eve', 'seen 2', 'Open', '{ErrorTriage.FunctionName}: 1 more', 'moved once counted', datetime(2026-12-03), 'u1', 'seen 2', 'Open', '{ErrorTriage.FunctionName}: 1 more',
            'came back', datetime(2026-12-01), 'u1', 'seen 1', 'Done', '', 'came back', datetime(2026-12-03), 'eve', 'seen 2', 'Open', '{ErrorTriage.FunctionName}: 1 more',
            'spoken of', datetime(2026-12-01), 'u1', 'a', 'Open', 'said', 'spoken of', datetime(2026-12-03), 'u1', 'a', 'Open', 'said more',
            'set back', datetime(2026-12-01), 'u1', 'a', 'Open', '', 'set back', datetime(2026-12-02), 'u1', 'a', 'Waiting', '', 'set back', datetime(2026-12-03), 'u1', 'a', 'Open', '']
            | extend Owner = 'Eve', Queue = '', Subject = 'web-interface', Title = 'A Title', WaitingOn = '', Recurrence = '', WaitsOn = dynamic([]), Due = '', Progress = '';

        """ + QueueTable.ChangedQuery();

    private static readonly IReadOnlyList<string> ReallyChanged = ["came back", "set back", "spoken of"];

    // One made-up turn whose lines silver judged every way, and whose answer landed hours after its prompt in the same writing, each word named for what should become of it, read by the graph's own queries and by recall's two roads while a switch is on or neither is.
    private static string PretendTurnedDown(string on) => $"""
        let Transcripts = datatable(UserId:string, Payload:dynamic, TranscriptId:string, Role:string, Answered:bool)['u1', dynamic(null), 't1', 'Exchange', true];
        let Nodes = datatable(NodeId:string, TranscriptId:string, Author:string, Created:datetime)['jest', 't1', 'User', datetime(2026-12-01), 'boat', 't1', 'User', datetime(2026-12-01), 'plan', 't1', 'User', datetime(2026-12-01),
            'lake', 't1', 'User', datetime(2026-12-01), 'kite', 't1', 'User', datetime(2026-12-01), 'unsaid', 't1', 'User', datetime(2026-12-01), 'coin', 't1', 'User', datetime(2026-12-01)];
        let Edges = datatable(SourceId:string, TargetId:string, Type:string, TranscriptId:string, Author:string, Created:datetime)['jest', 'boat', 'on', 't1', 'User', datetime(2026-12-01), 'boat', 'plan', 'on', 't1', 'User', datetime(2026-12-01), 'boat', 'lake', 'on', 't1', 'User', datetime(2026-12-01)];
        let NodeVerdicts = datatable(UserId:string, NodeId:string, TranscriptId:string, IsThing:bool, Judged:datetime)[];
        let SilverNodes = datatable(UserId:string, SilverNodeId:string, Words:string, BronzeNodeIds:dynamic, IsCurrent:bool, Made:datetime, ChunkIds:dynamic)[];
        let GoldNodes = datatable(UserId:string, GoldNodeId:string, Words:string, BronzeNodeIds:dynamic, IsCurrent:bool, Made:datetime, ChunkIds:dynamic)[];
        let SilverChunks = datatable(UserId:string, SilverId:string, Subject:string, Chunk:string, Kind:string, BronzeKeys:dynamic, TranscriptIds:dynamic, ValidFrom:datetime, ValidTo:datetime, IsCurrent:bool, Rechunked:datetime)['u1', 's1', '', 'silver by hand: a boat', 'fact', dynamic(['t1|UserSummary|9']), dynamic(['t1']), datetime(2026-12-01), datetime(null), true, datetime(2026-12-01),
            'u1', 's2', '', 'silver stands: a boat', 'fact', dynamic(['t1|UserSummary|9']), dynamic(['t1']), datetime(2026-12-01), datetime(null), true, datetime(2026-12-01)];
        let GoldChunks = datatable(UserId:string, Subject:string, Chunk:string, Kind:string, FirstSaid:datetime, LastSaid:datetime, TranscriptIds:dynamic, ChunkKeys:dynamic, Distilled:datetime, SilverIds:dynamic, GoldId:string, GoldIds:dynamic, IsCurrent:bool, Topic:string)[];
        let EntityVectors = datatable(Entity:string, Embedding:dynamic, Created:datetime)['silver by hand: a boat', dynamic([1.0, 0.0]), datetime(2026-12-01), 'silver stands: a boat', dynamic([1.0, 0.0]), datetime(2026-12-01)];
        let Chunks = datatable(UserId:string, TranscriptId:string, Author:string, Position:int, Kind:string, Chunk:string, Created:datetime, Write:long)['u1', 't1', 'UserSummary', 0, 'fact', 'dropped: a jest about a boat', datetime(2026-12-01), 2, 'u1', 't1', 'UserSummary', 1, 'fact', 'stands: a boat', datetime(2026-12-01), 2,
            'u1', 't1', 'UserSummary', 2, 'fact', 'refused: a plan', datetime(2026-12-01), 2, 'u1', 't1', 'UserSummary', 3, 'fact', 'let back: a lake', datetime(2026-12-01), 2, 'u1', 't1', 'UserSummary', 4, 'fact', 'chunked again: a kite', datetime(2026-12-01), 2,
            'u1', 't1', 'UserSummary', 5, 'fact', 'written over: a boat', datetime(2026-12-01), 1, 'u1', 't1', 'UserSummary', 6, 'fact', 'by hand: a boat and a coin', datetime(2026-12-01), 2, 'u1', 't1', 'UserSummary', 7, 'fact', 'by hand and back: a boat', datetime(2026-12-01), 2, 'u1', 't1', 'EveSummary', 1, 'fact', 'hours later: a boat', datetime(2026-12-01T05:00:00), 2] | extend Embedding = dynamic([1.0, 0.0]);
        let SilverQuarantine = datatable(UserId:string, BronzeKeys:dynamic, Chunk:string, Reason:string, Rechunked:datetime)['u1', dynamic(['t1|UserSummary|9']), 'silver by hand: a boat', '{MemoryThumbs.Down}, {ChunkTiers.Silver}', datetime(2026-12-02), 'u1', dynamic(['t1|UserSummary|0']), 'dropped: a jest about a boat', '{TurnedDownLines.Dropped}: joke', datetime(2026-12-02),
            'u1', dynamic(['t1|UserSummary|2']), 'refused: a plan', '{TurnedDownLines.Refused}: no day', datetime(2026-12-02), 'u1', dynamic(['t1|UserSummary|3']), 'let back: a lake', '{TurnedDownLines.Dropped}: joke', datetime(2026-12-02),
            'u1', dynamic(['t1|UserSummary|3']), 'let back: a lake', '{TurnedDownLines.Stands}', datetime(2026-12-03), 'u1', dynamic(['t1|UserSummary|4']), 'its older words: a kite', '{TurnedDownLines.Dropped}: joke', datetime(2026-12-02),
            'u1', dynamic(['t1|UserSummary|6']), 'by hand: a boat and a coin', '{MemoryThumbs.Down}, {ChunkTiers.Bronze}: nonsense', datetime(2026-12-02), 'u1', dynamic(['t1|UserSummary|6']), 'by hand: a boat and a coin', '{TurnedDownLines.Stands}', datetime(2026-12-03),
            'u1', dynamic(['t1|UserSummary|7']), 'by hand and back: a boat', '{MemoryThumbs.Down}, {ChunkTiers.Bronze}', datetime(2026-12-02), 'u1', dynamic(['t1|UserSummary|7']), 'by hand and back: a boat', '{MemoryThumbs.Back}, {ChunkTiers.Bronze}', datetime(2026-12-03)];
        let Heuristics = datatable(Id:string, Threshold:real, Retired:bool, Timestamp:datetime)['{RecallRankSetting.DroppedLeftOut.HeuristicId}', 1.0, false, datetime(2026-12-01), '{on}', 0.0, false, datetime(2026-12-02), '{on}', 1.0, false, datetime(2026-12-03),
            '{RecallRankSetting.DroppedLeftOut.HeuristicId}', {(on == RecallRankSetting.DroppedLeftOut.HeuristicId ? "1.0" : "0.0")}, false, datetime(2026-12-04)];

        """;

    private static readonly IReadOnlyList<string> TurnedDownWords = ["jest", "boat", "plan", "lake", "kite"];

    // Each switch by itself and then neither, with the four reads of each: the graph's nodes, its lines, recall through those words, and recall over every memory.
    // Made-up rows were never taken in, so the time they were said stands in for when they landed.
    public static IReadOnlyList<(string On, IReadOnlyList<string> Queries)> PretendTurnedDownQueries { get; } = new[] { RecallRankSetting.DroppedLeftOut.HeuristicId, RecallRankSetting.RefusedLeftOut.HeuristicId, "neither" }.Select(on => (on, (IReadOnlyList<string>)new[]
    {
        new GraphNodesReader(NothingRead, userIds: ["u1"]).BuildNodesQuery(),
        new GraphTrailsReader(NothingRead, userIds: ["u1"]).BuildTrailsQuery(),
        ChunkRecall.Pile([[1.0, 0.0]], "u1", string.Empty, NodeRecall.PageRules, new NodeRecall.Matches(PretendAsked, TurnedDownWords.Select(word => new JsonObject { [NodeRecall.PathColumn] = new JsonArray("node", word, 2, 1, new JsonArray(), 1.0, 1.0) }).ToList())),
        ChunkRecall.Pile([[1.0, 0.0]], "u1", string.Empty),
    }.Select(query => PretendTurnedDown(on) + query.Replace("ingestion_time()", "Created", StringComparison.Ordinal)).ToList())).ToList();

    public static string TurnedDownLine(string on, IReadOnlyList<IReadOnlyList<KustoRow>> read)
    {
        string Said(IReadOnlyList<KustoRow> rows) => string.Join("+", rows.Select(row => (row.Text("Chunk") ?? string.Empty).Split(':')[0]).Order(StringComparer.Ordinal));
        return $"{on}: {string.Join("+", read[0].Select(row => row.Text("name")).Order(StringComparer.Ordinal))}, {string.Join("+", read[1].Select(row => $"{row.Text("SourceId")}>{row.Text("TargetId")}").Order(StringComparer.Ordinal))}, {Said(read[2])}, {Said(read[3])}";
    }

    // Four made-up turns, the first read by the dictionary alone and the rest by the prompt too, each word named for what should become of it: one the prompt gave the second time it read its turn, one it gave only the
    // first time, one only the dictionary found, and a turn in which the prompt found nothing. The reads are everyone's who reads Bronze nodes, with the prompt's names on.
    private static string PretendNamed { get; } = $"""
        let Transcripts = datatable(UserId:string, Payload:dynamic, TranscriptId:string, Role:string, Answered:bool)['u1', dynamic(null), 't1', 'Exchange', true, 'u1', dynamic(null), 't2', 'Exchange', true, 'u1', dynamic(null), 't3', 'Exchange', true];
        let Nodes = datatable(NodeId:string, TranscriptId:string, Author:string, Created:datetime)['boat', 't1', 'User', datetime(2026-12-01), 'word', 't2', 'User', datetime(2026-12-02), 'truck', 't2', 'User', datetime(2026-12-02), 'hers', 't2', 'Eve', datetime(2026-12-02), 'beep', 't3', 'User', datetime(2026-12-03)];
        let Edges = datatable(SourceId:string, TargetId:string, Type:string, TranscriptId:string, Author:string, Created:datetime)['boat', 'lake', 'on', 't1', 'User', datetime(2026-12-01), 'word', 'truck', 'on', 't2', 'User', datetime(2026-12-02)];
        let BronzeNodes = datatable(UserId:string, TranscriptId:string, Author:string, Position:int, NodeId:string, Words:string, TypeId:string, Model:string, Created:datetime, Write:long)['u1', 't2', 'User', 1, 'first time', 'first time', 'other', 'm', datetime(2026-12-02), 1,
            'u1', 't2', 'User', 1, 'hand picture', 'hand picture', 'object', 'm', datetime(2026-12-02), 2, 'u1', 't2', 'User', 2, 'truck', 'truck', 'object', 'm', datetime(2026-12-02), 2, 'u1', 't2', 'User', 3, 'alex', 'Alex', 'person', 'm', datetime(2026-12-02), 2, 'u1', 't3', 'User', -1, '', '', '', 'm', datetime(2026-12-03), 1];
        let BronzeEdges = datatable(UserId:string, TranscriptId:string, Author:string, Position:int, SourceId:string, Type:string, TargetId:string, Kind:string, Denied:bool, Model:string, Created:datetime, Write:long)['u1', 't2', 'User', 2, 'first time', 'has', 'truck', 'fact', false, 'm', datetime(2026-12-02), 1,
            'u1', 't2', 'User', 4, 'alex', 'owns', 'truck', 'fact', true, 'm', datetime(2026-12-02), 2, 'u1', 't2', 'User', 5, 'alex', 'has', 'truck', 'fact', true, 'm', datetime(2026-12-02), 2,
            'u1', 't2', 'User', 6, 'alex', 'sells', 'truck', 'question', false, 'm', datetime(2026-12-02), 2, 'u1', 't2', 'User', 7, 'hand picture', 'in', 'truck', 'fact', false, 'm', datetime(2026-12-02), 2];
        let SilverEdges = datatable(UserId:string, SilverEdgeId:string, SourceId:string, Type:string, TargetId:string, Denied:bool, BronzeEdgeIds:dynamic, TranscriptIds:dynamic, IsCurrent:bool, Reason:string, Said:datetime, Made:datetime)[
            'u1', 'e1', 'alex', 'an older version', 'truck', true, dynamic(['t2|User|alex|not owns|truck']), dynamic(['t2']), true, '', datetime(2026-12-02), datetime(2026-12-03),
            'u1', 'e1', 'alex', 'owns', 'truck', true, dynamic(['t2|User|alex|not owns|truck', 't2|User|alex|not has|truck']), dynamic(['t2']), true, '', datetime(2026-12-02), datetime(2026-12-04),
            'u1', 'e2', 'alex', 'sells', 'truck', false, dynamic(['t2|User|alex|sells|truck']), dynamic(['t2']), false, 'asked', datetime(2026-12-02), datetime(2026-12-04)];
        let NodeVerdicts = datatable(UserId:string, NodeId:string, TranscriptId:string, IsThing:bool, Reason:string, Judged:datetime)[];
        let SilverNodes = datatable(UserId:string, SilverNodeId:string, Words:string, BronzeNodeIds:dynamic, IsCurrent:bool, Made:datetime, ChunkIds:dynamic)[];
        let GoldNodes = datatable(UserId:string, GoldNodeId:string, Words:string, BronzeNodeIds:dynamic, IsCurrent:bool, Made:datetime, ChunkIds:dynamic)[] | extend SilverNodeIds = dynamic([]);
        let SilverChunks = datatable(UserId:string, SilverId:string, Subject:string, Chunk:string, Kind:string, BronzeKeys:dynamic, TranscriptIds:dynamic, ValidFrom:datetime, ValidTo:datetime, IsCurrent:bool, Rechunked:datetime)[];
        let GoldChunks = datatable(UserId:string, Subject:string, Chunk:string, Kind:string, FirstSaid:datetime, LastSaid:datetime, TranscriptIds:dynamic, ChunkKeys:dynamic, Distilled:datetime, SilverIds:dynamic, GoldId:string, GoldIds:dynamic, IsCurrent:bool, Topic:string)[];
        let SilverQuarantine = datatable(UserId:string, BronzeKeys:dynamic, Chunk:string, Reason:string, Rechunked:datetime)[];
        let Heuristics = datatable(Id:string, Threshold:real, Retired:bool, Timestamp:datetime)[];
        let EntityVectors = datatable(Entity:string, Embedding:dynamic, Created:datetime)['hand picture', dynamic([1.0, 0.0]), datetime(2026-12-04), 'word', dynamic([1.0, 0.0]), datetime(2026-12-04), 'first time', dynamic([1.0, 0.0]), datetime(2026-12-04), 'beep', dynamic([1.0, 0.0]), datetime(2026-12-04),
            'truck', dynamic([0.0, 1.0]), datetime(2026-12-04), 'boat', dynamic([0.0, 1.0]), datetime(2026-12-04)];
        let Chunks = datatable(UserId:string, TranscriptId:string, Author:string, Position:int, Kind:string, Chunk:string, Created:datetime, Write:long)['u1', 't1', 'UserSummary', 0, 'fact', 'on the lake: a boat', datetime(2026-12-01), 1, 'u1', 't2', 'UserSummary', 0, 'fact', 'both words: pictures of a hand', datetime(2026-12-02), 1,
            'u1', 't2', 'UserSummary', 1, 'fact', 'one word: a picture of a lake', datetime(2026-12-02), 1, 'u1', 't2', 'UserSummary', 2, 'fact', 'its name: no truck is owned', datetime(2026-12-02), 1, 'u1', 't2', 'UserSummary', 3, 'fact', 'superseded: a word', datetime(2026-12-02), 1,
            'u1', 't3', 'UserSummary', 0, 'fact', 'nothing found: a beep', datetime(2026-12-03), 1] | extend Embedding = dynamic([1.0, 0.0]);

        """;

    private static readonly BronzeRows NamedRows = new(true, "u1", "Alex Lee");

    public static IReadOnlyList<string> PretendNamedQueries { get; } = new[]
    {
        new GraphNodesReader(NothingRead, nodesTable: NamedRows.Nodes(), userIds: ["u1"]).BuildNodesQuery(),
        new GraphTrailsReader(NothingRead, NamedRows.Edges(), userIds: ["u1"]).BuildTrailsQuery(),
        NodeMaking.MentionsQuery("u1", ["t1", "t2", "t3"], NamedRows),
        NodeRecall.MatchedQuery(PretendAsked with { Rows = NamedRows }, "u1"),
        ChunkRecall.Pile([[1.0, 0.0]], "u1", string.Empty, NodeRecall.PageRules, new NodeRecall.Matches(PretendAsked with { Rows = NamedRows },
            new[] { "boat", "hand picture", "truck", "word", "beep" }.Select(word => new JsonObject { [NodeRecall.PathColumn] = new JsonArray("node", word, 2, 1, new JsonArray(), 1.0, 1.0) }).ToList())),
    }.Select(query => PretendNamed + query.Replace("ingestion_time()", "Created", StringComparison.Ordinal)).ToList();

    public static (Outcome Outcome, string Detail) JudgePretendNamed(IReadOnlyList<IReadOnlyList<KustoRow>> read)
    {
        static string All(IEnumerable<string?> each) => string.Join("+", each.Order(StringComparer.Ordinal));
        string found = $"drawn {All(read[0].Select(row => row.Text("name")))}, {All(read[1].Select(row => $"{row.Text("SourceId")} {row.Text("Type")} {row.Text("TargetId")}{(row.Number("RelationshipCount") is > 1 ? " twice" : string.Empty)}"))}; for Silver {All(read[2].Select(row => $"{row.Text("NodeId")}{(row.Bool(BronzeRows.ByPromptColumn) == true ? " by the prompt" : string.Empty)}"))}; "
            + $"matched {MatchedAs(read[3])}; led to {All(read[4].Select(row => (row.Text("Chunk") ?? string.Empty).Split(':')[0]))}";
        return (found == "drawn alex+boat+hand picture+truck, alex not owns truck+boat on lake+hand picture in truck; for Silver alex by the prompt+boat+hand picture by the prompt+truck by the prompt; matched boat Bronze  1 at 0/1, hand picture Bronze  1 at 1/0, truck Bronze  1 at 0/1; led to both words+its name+on the lake"
            ? Outcome.Answered : Outcome.Failed, found);
    }

    // Made-up lines between three things, each Silver edge by its turn: two a Gold edge holds, the second said the other way round; a new one between the same two; one in a line as it should be and one a later line ended; one whose turn
    // was read again without it; one with an end in no Gold node; and one whose Gold edge still stands between a node that is no more.
    private static string PretendLines { get; } = Lines(
    [
        ("e1", "n1", "pat", "owns", "boat", "n2"), ("e2", "n2", "boat", "belongs to", "pat", "n1"), ("e3", "n1", "pat", "sold", "boat", "n2"), ("e4", "n1", "pat", "likes", "kite", "n3"), ("e5", "n2", "boat", "near", "kite", "n3"), ("e6", "n1", "pat", "sees", "owl", "n9"),
        ("e7", "n1", "pat", "hates", "kite", "n3"), ("e8", "n2", "boat", "by", "kite", "n3"),
    ],
    [
        ("g1", "A", "owns", "B", "'e1', 'e2'", "'e2'", ""), ("g2", "A", "fond of", "C", "'e4'", "", ""), ("g3", "B", "near", "C", "'e5'", "", ""), ("g4", "A", "hates", "C", "'e7'", "", "g2"), ("g5", "OLD", "beside", "B", "'e8'", "'e8'", ""),
    ]);

    private static string Lines(IReadOnlyList<(string Id, string From, string Source, string Verb, string Target, string To)> silver, IReadOnlyList<(string Id, string From, string Relation, string To, string Holds, string Turned, string By)> gold)
        => $"""
        let Edges = datatable(SourceId:string, TargetId:string, Type:string, TranscriptId:string, Author:string, Created:datetime)[];
        let BronzeNodes = datatable(UserId:string, TranscriptId:string, Author:string, Write:long)[{string.Join(", ", silver.Select(each => $"'u1', 't-{each.Id}', 'User', {(each.Id == "e5" ? 2 : 1)}"))}];
        let BronzeEdges = datatable(UserId:string, TranscriptId:string, Author:string, SourceId:string, Type:string, TargetId:string, Denied:bool, Created:datetime, Write:long)[{string.Join(", ", silver.Select(each => $"'u1', 't-{each.Id}', 'User', '{each.Source}', '{each.Verb}', '{each.Target}', false, datetime(2026-12-02), 1"))}];
        let SilverEdges = datatable(UserId:string, SilverEdgeId:string, FromNodeId:string, ToNodeId:string, SourceId:string, Type:string, TargetId:string, Verbs:dynamic, Kind:string, Denied:bool, BronzeEdgeIds:dynamic, TranscriptIds:dynamic, IsCurrent:bool, Reason:string, Said:datetime, Made:datetime)[{
            string.Join(", ", silver.Select(each => $"'u1', '{each.Id}', '{each.From}', '{each.To}', '{each.Source}', '{each.Verb}', '{each.Target}', dynamic(['{each.Verb}']), 'fact', false, dynamic(['t-{each.Id}|User|{each.Source}|{each.Verb}|{each.Target}']), dynamic(['t-{each.Id}']), true, '', datetime(2026-12-02), datetime(2026-12-03)"))}];
        let GoldNodes = datatable(UserId:string, GoldNodeId:string, SilverNodeIds:dynamic, IsCurrent:bool, Made:datetime)['u1', 'A', dynamic(['n1']), true, datetime(2026-12-03), 'u1', 'B', dynamic(['n2']), true, datetime(2026-12-03), 'u1', 'C', dynamic(['n3']), true, datetime(2026-12-03), 'u1', 'OLD', dynamic(['n3']), false, datetime(2026-12-03)];
        let GoldEdges = datatable(UserId:string, GoldEdgeId:string, FromGoldNodeId:string, ToGoldNodeId:string, Relation:string, SilverEdgeIds:dynamic, TurnedEdgeIds:dynamic, IsCurrent:bool, ReplacedBy:string, Made:datetime)[{
            string.Join(", ", gold.Select(each => $"'u1', '{each.Id}', '{each.From}', '{each.To}', '{each.Relation}', dynamic([{each.Holds}]), dynamic([{each.Turned}]), {(each.By.Length == 0 ? "true" : "false")}, '{each.By}', datetime(2026-12-04)"))}];

        """;

    public static string PretendDueEdgesQuery { get; } = PretendLines + GoldEdgeMaking.DueQuery(NamedRows, "u1", GoldMaking.Failed.None);
    public static string PretendDrawnEdgesQuery { get; } = PretendLines + NamedRows.Edges() + " | order by SourceId asc, Type asc, TargetId asc";

    public static (Outcome Outcome, string Detail) JudgePretendLines(IReadOnlyList<KustoRow> due, IReadOnlyList<KustoRow> drawn)
    {
        string found = $"due {string.Join(", ", due.GroupBy(row => row.Text("Pair")).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}: {string.Join("+", pair.Select(row => row.Text("SilverEdgeId") ?? string.Empty).Order(StringComparer.Ordinal))}"))}; "
            + $"drawn {string.Join(", ", drawn.Select(row => $"{row.Text("SourceId")} {row.Text("Type")} {row.Text("TargetId")}"))}";
        return (found == "due A|B: e1+e2+e3, B|C: e8, B|OLD: ; drawn kite beside boat, pat fond of kite, pat owns boat, pat owns boat, pat sees owl, pat sold boat" ? Outcome.Answered : Outcome.Failed, found);
    }

    // What the copy's own turn was named by the prompt, looked for with its names read: the longest of two words or more, since the dictionary finds single words.
    public static Call ReadByPrompt(bool on) => new(ConfigureAnswer.SetEnrichSettingsFunctionName, new JsonObject { [ConfigureAnswer.BronzeNodesFromPromptKey] = on ? 1 : 0 }, SignedInFrom(OwnerPress.FromPage));

    // Whether a switch was saved, since one that wasn't reads later just like what it turns on being broken.
    public static (Outcome Outcome, string Detail) JudgePressed(int status, string body)
        => status == 200 && OutputOf(body)?["saved"] is JsonValue saved && saved.TryGetValue(out bool kept) && kept
            ? (Outcome.Answered, "the switch was saved") : (Outcome.Failed, $"the switch was not saved, it answered {status}: {OneLine(body)}");

    // The person's own name comes last, since older turns hold it and finding it may prove nothing of the switch.
    public static string? NameToFind(IReadOnlyList<KustoRow> named)
        => named.Where(row => row.Text("What") == "node").Select(row => row.Text("Source") ?? string.Empty).Where(name => name.Contains(' ')).OrderBy(name => name.Equals(PersonsName, StringComparison.OrdinalIgnoreCase)).ThenByDescending(name => name.Length).ThenBy(name => name, StringComparer.Ordinal).FirstOrDefault();

    public static Call FindNamed(string name) => new(NodeMaking.LineageFunctionName, new JsonObject { ["userId"] = UserId, [NodeMaking.WordField] = name });

    public static (Outcome Outcome, string Detail) JudgeFound(int status, string body, string name)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;
        var node = (OutputOf(body)?["bronze"] as JsonArray)?.FirstOrDefault(each => each?["word"]?.ToString() == name);
        return node?["said"]?.ToString() is { Length: > 0 }
            ? (Outcome.Answered, $"\"{name}\" read back as the prompt named it, in {(node["chunks"] as JsonArray)?.Count ?? 0} memories")
            : (Outcome.Failed, $"200, without \"{name}\", which the prompt named: {OneLine(OutputOf(body)?.ToString())}");
    }

    // What the copy's own turns have had turned down, by how: said and not judged, since a real model decides it.
    public static string TurnedDownHereQuery { get; } = $"{EveTables.SilverQuarantine} | where UserId == {KustoText.Quote(UserId)} and {TurnedDownLines.BySilver} | summarize Lines = count() by How = tostring(split(Reason, ':')[0]) | order by How asc";

    // What the page lists as turned down by hand, over those same rows: one let back since is not on it, nor one silver turned down.
    public static string PretendButterfliesQuery { get; } = PretendTurnedDown("neither") + MemoryThumbs.ListQuery("u1");

    public static (Outcome Outcome, string Detail) JudgeTurnedDown(IReadOnlyList<string> lines, IReadOnlyList<KustoRow> here, IReadOnlyList<KustoRow> butterflies)
    {
        string listed = string.Join(" / ", MemoryThumbs.Presses(butterflies).Select(press => $"{press.Why}>{string.Join("+", press.Memories.Select(each => $"{each.Tier} {each.Chunk}"))}"));
        if (listed != $"nonsense>{ChunkTiers.Silver} silver by hand: a boat+{ChunkTiers.Bronze} by hand: a boat and a coin")
            return (Outcome.Failed, $"the list of what was turned down by hand is wrong: {listed}");
        const string rest = "by hand and back+chunked again+dropped+let back+refused+stands", dropped = "by hand and back+chunked again+let back+refused+stands", refused = "by hand and back+chunked again+dropped+let back+stands";
        // An answer is none of the person's words, so the graph leads to none of it and recall over every memory holds it, and the Silver he let stand, which no node leads to.
        static string Later(string lines) => string.Join("+", lines.Split('+').Append("hours later").Append("silver stands").Order(StringComparer.Ordinal));
        string[] right = [$"{RecallRankSetting.DroppedLeftOut.HeuristicId}: boat+kite+lake+plan+unsaid, boat>lake+boat>plan, {dropped}, {Later(dropped)}",
            $"{RecallRankSetting.RefusedLeftOut.HeuristicId}: boat+jest+kite+lake+unsaid, boat>lake+jest>boat, {refused}, {Later(refused)}", $"neither: boat+jest+kite+lake+plan+unsaid, boat>lake+boat>plan+jest>boat, {rest}, {Later(rest)}"];
        return lines.SequenceEqual(right) ? (Outcome.Answered, "a line silver dropped and one it refused left out of recall and the graph, each by its own switch and with the words nothing else says, and one turned down by hand, a Silver too, whatever the switches and silver say; one let back, one chunked again, an answer that landed hours after its prompt and the rest stay, and a writing written over is gone. " + (here.Count == 0 ? "No line of the copy's own turns is turned down yet" : $"Of the copy's own turns: {string.Join(", ", here.Select(row => $"{row.Text("How")} {row.Text("Lines")}"))}"))
            : (Outcome.Failed, $"what silver turned down was left out wrong: {string.Join(" / ", lines.Except(right))}");
    }

    // Made-up memories a thumb is put on, over real rows: one turn chunked again after its Silver was made, so the line its key names is another thought and its own stands one place on,
    // one whose Silver names another thought though both lines were there before it, and one whose Silver stands alone on a line worded otherwise. When each row landed stands in for ingestion_time().
    private static string PretendThumbed { get; } = $"""
        let Chunks = datatable(UserId:string, TranscriptId:string, Author:string, Position:int, Chunk:string, Embedding:dynamic, Created:datetime, Landed:datetime, Write:long)[
            'u1', 'again', 'UserSummary', 4, 'the older writing of it', dynamic([1.0, 0.0]), datetime(2026-12-01), datetime(2026-12-01), 0, 'u1', 'again', 'UserSummary', 5, 'a wish for an arrow', dynamic([0.0, 1.0]), datetime(2026-12-01), datetime(2026-12-01), 0,
            'u1', 'again', 'UserSummary', 4, 'another thought in its place', dynamic([0.0, 1.0]), datetime(2026-12-01), datetime(2026-12-03), 1796256000000, 'u1', 'again', 'UserSummary', 5, 'the same, one place on', dynamic([1.0, 0.1]), datetime(2026-12-01), datetime(2026-12-03), 1796256000000,
            'u1', 'again', 'EveSummary', 1, 'what eve said', dynamic([0.0, 1.0]), datetime(2026-12-01), datetime(2026-12-03), 1796256000000,
            'u1', 'never again', 'UserSummary', 1, 'its one line, worded otherwise', dynamic([0.0, 1.0]), datetime(2026-12-01), datetime(2026-12-01), 0, 'u1', 'never again', 'UserSummary', 2, 'a line beside it', dynamic([0.0, 1.0]), datetime(2026-12-01), datetime(2026-12-01), 0,
            'u1', 'one place off', 'UserSummary', 4, 'a true thought beside it', dynamic([0.0, 1.0]), datetime(2026-12-01), datetime(2026-12-01), 0, 'u1', 'one place off', 'UserSummary', 5, 'the kite, as it was said', dynamic([1.0, 0.1]), datetime(2026-12-01), datetime(2026-12-01), 0,
            'u2', 'of somebody else', 'UserSummary', 4, 'The boat is a coat.', dynamic([1.0, 0.0]), datetime(2026-12-01), datetime(2026-12-01), 0];
        let SilverChunks = datatable(UserId:string, SilverId:string, Subject:string, Chunk:string, Kind:string, BronzeKeys:dynamic, TranscriptIds:dynamic, ValidFrom:datetime, ValidTo:datetime, IsCurrent:bool, Rechunked:datetime)[
            'u1', 's1', '', 'The boat is a coat.', 'fact', dynamic(['again|UserSummary|4']), dynamic(['again']), datetime(2026-12-01), datetime(null), true, datetime(2026-12-02),
            'u1', 's3', '', 'The kite sings.', 'fact', dynamic(['one place off|UserSummary|4']), dynamic(['one place off']), datetime(2026-12-01), datetime(null), true, datetime(2026-12-02),
            'u1', 's2', '', 'The lamp leans.', 'fact', dynamic(['never again|UserSummary|1']), dynamic(['never again']), datetime(2026-12-01), datetime(null), true, datetime(2026-12-02)];
        let GoldChunks = datatable(UserId:string, Subject:string, Chunk:string, Kind:string, FirstSaid:datetime, LastSaid:datetime, TranscriptIds:dynamic, ChunkKeys:dynamic, Distilled:datetime, SilverIds:dynamic, GoldId:string, GoldIds:dynamic, IsCurrent:bool, Topic:string)[
            'u1', '', 'A Gold of that Silver', 'fact', datetime(2026-12-01), datetime(2026-12-01), dynamic(['again']), dynamic(['again|UserSummary|4']), datetime(2026-12-04), dynamic(['s1']), 'g1', dynamic([]), true, ''];
        let EntityVectors = datatable(Entity:string, Embedding:dynamic, Created:datetime)['The boat is a coat.', dynamic([1.0, 0.0]), datetime(2026-12-02), 'A Gold of that Silver', dynamic([1.0, 0.0]), datetime(2026-12-04), 'The lamp leans.', dynamic([1.0, 0.0]), datetime(2026-12-02), 'The kite sings.', dynamic([1.0, 0.0]), datetime(2026-12-02)];

        """;

    // Each memory a thumb is put on, and what should go with it; the words only an older writing held are no memory now.
    public static IReadOnlyList<(string Memory, string Takes)> PretendThumbs { get; } =
        [("The boat is a coat.", "A Gold of that Silver+The boat is a coat.+the same, one place on"), ("A Gold of that Silver", "A Gold of that Silver+The boat is a coat.+the same, one place on"), ("The lamp leans.", "The lamp leans.+its one line, worded otherwise"), ("The kite sings.", "The kite sings.+the kite, as it was said"), ("the older writing of it", "")];

    public static async Task<string> PretendThumbTakesAsync(string memory, Func<string, Task<IReadOnlyList<KustoRow>>> read)
        => string.Join("+", (await MemoryThumbs.FindAsync(query => read(PretendThumbed + query.Replace("ingestion_time()", "Landed", StringComparison.Ordinal)), "u1", memory, string.Empty).ConfigureAwait(false)).Select(each => each.Chunk).Order(StringComparer.Ordinal));

    public static (Outcome Outcome, string Detail) JudgePretendThumbs(IReadOnlyList<string> took)
    {
        var wrong = PretendThumbs.Zip(took).Where(each => each.First.Takes != each.Second).Select(each => $"{each.First.Memory}: {each.Second}").ToList();
        return wrong.Count == 0 && took.Count == PretendThumbs.Count ? (Outcome.Answered, "what says the same goes with it, wherever its line stands now, and a thought that stands in its line's place stays, written since or before; a line worded otherwise goes where it was there before its Silver and nothing else says it")
            : (Outcome.Failed, $"a thumb took the wrong memories: {string.Join(" / ", wrong)}");
    }

    // What an erase for one person takes from the texts kept for speed, over made-up rows left after that person's own are gone, each text named for what still holds it.
    private const string HeldByNothing = "held by nothing";
    private static IReadOnlyList<string> PretendTexts { get; } = [HeldByNothing, "a word in a turn", "a silver memory", "a gold memory", "alex", "a silver node", "a gold node"];

    public static string PretendUnheldQuery { get; } = $"""
        let EntityVectors = datatable(Entity:string)[{string.Join(", ", PretendTexts.Select(text => $"'{text}'"))}];
        let TranscriptEntities = datatable(Entity:string)['a word in a turn'];
        let SilverChunks = datatable(UserId:string, SilverId:string, Subject:string, Chunk:string, Kind:string, BronzeKeys:dynamic, TranscriptIds:dynamic, ValidFrom:datetime, ValidTo:datetime, IsCurrent:bool, Rechunked:datetime)[
            'u2', 's1', '', 'a silver memory', 'fact', dynamic([]), dynamic(['t1']), datetime(2026-12-01), datetime(null), true, datetime(2026-12-02)];
        let GoldChunks = datatable(UserId:string, Subject:string, Chunk:string, Kind:string, FirstSaid:datetime, LastSaid:datetime, TranscriptIds:dynamic, ChunkKeys:dynamic, Distilled:datetime, SilverIds:dynamic, GoldId:string, GoldIds:dynamic, IsCurrent:bool, Topic:string)[
            'u2', '', 'a gold memory', 'fact', datetime(2026-12-01), datetime(2026-12-01), dynamic(['t1']), dynamic([]), datetime(2026-12-04), dynamic(['s1']), 'g1', dynamic([]), true, ''];
        let BronzeNodes = datatable(NodeId:string, Words:string)['alex', 'Alex', '', ''];
        let SilverNodes = datatable(Words:string)['a silver node'];
        let GoldNodes = datatable(Words:string)['a gold node'];

        """ + maas.Purge.PurgeRecordedData.UnheldTextsQuery;

    public static string HashOf(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public static (Outcome Outcome, string Detail) JudgePretendUnheld(IReadOnlyList<KustoRow> rows)
    {
        var named = PretendTexts.ToDictionary(HashOf, StringComparer.Ordinal);
        string taken = string.Join(", ", rows.Select(row => row.Text("Id") ?? string.Empty).Select(id => named.GetValueOrDefault(id, id)).Order(StringComparer.Ordinal));
        return taken == HeldByNothing ? (Outcome.Answered, "the text nothing holds alone, and every name, word and memory somebody else still has stays")
            : (Outcome.Failed, $"an erase for one person would take: {(taken.Length == 0 ? "nothing" : taken)}");
    }

    public static (Outcome Outcome, string Detail) JudgePretendQueue(IReadOnlyList<KustoRow> rows)
    {
        var changed = QueueTable.Changed(rows);
        var onTheThird = changed.Where(each => each.Value.UtcDateTime.Day == 3).Select(each => each.Key).Order(StringComparer.Ordinal).ToList();
        return (changed.Count == 7 && onTheThird.SequenceEqual(ReallyChanged) ? Outcome.Answered : Outcome.Failed, $"of {changed.Count} items, last changed by what was done last: {string.Join(", ", onTheThird)}");
    }

    // Made-up transcripts in place of the real ones, each named for why it is found or not, searched for two words on December 22 in Chicago.
    public static string PretendSearchQuery { get; } = """
        let Transcripts = datatable(Timestamp:datetime, ExchangeId:string, TranscriptId:string, Role:string, UserId:string, Prompt:string, Response:string, Payload:dynamic)[
            datetime(2026-12-23T06:00:00Z), 'e1', 'the next day', 'Exchange', 'u1', 'The shed is green', '', dynamic({}),
            datetime(2026-12-23T05:59:00Z), 'e2', 'said', 'Exchange', 'u1', 'The Shed', 'It is green', dynamic({"Channel":"claude"}),
            datetime(2026-12-22T20:00:00Z), 'e3', 'one word', 'Exchange', 'u1', 'The shed', '', dynamic({}),
            datetime(2026-12-22T19:00:00Z), 'e4', 'remembered', 'Exchange', 'u1', 'What color is it?', 'Green', dynamic({}),
            datetime(2026-12-22T18:00:00Z), 'e5', 'pasted', 'Exchange', 'u1', 'Read this', '', dynamic({"Pasted":"A long page about a shed"}),
            datetime(2026-12-22T17:00:00Z), 'e6', 'of somebody else', 'Exchange', 'u2', 'The shed is green', '', dynamic({})];
        let Chunks = datatable(TranscriptId:string, Chunk:string)['remembered', 'It has a color', 'one word', 'The shed stands'];
        let SilverChunks = datatable(UserId:string, Chunk:string, TranscriptIds:dynamic)['u1', 'The shed is green', dynamic(['remembered']), 'u2', 'The shed is green', dynamic(['one word'])];
        let GoldChunks = datatable(UserId:string, Chunk:string, TranscriptIds:dynamic)['u1', 'The barn is green', dynamic(['pasted'])];

        """ + TranscriptSearch.Read("shed green December 22", new DateOnly(2026, 12, 31)).Query("u1", 0, TimeZoneInfo.FindSystemTimeZoneById("America/Chicago"));

    public static (Outcome Outcome, string Detail) JudgePretendSearch(IReadOnlyList<KustoRow> rows)
    {
        string found = string.Join(", ", rows.Select(row => $"{row.Text("Place")} {row.Text("TurnId")} [{row.Text("Remembered")}] {row.Text("PastedLength")} of {row.Text("Total")}"));
        return found == "1 said [] 0 of 3, 3 remembered [The shed is green] 0 of 3, 4 pasted [The barn is green] 24 of 3"
            ? (Outcome.Answered, "the three that hold both words that day, in what was said, pasted or remembered, and nobody else's")
            : (Outcome.Failed, $"the search found wrong: {found}");
    }

    // Made-up turns in place of the real ones, each named for why it is read or not: when each row landed stands in for ingestion_time(), and the mark stands at noon.
    public static string PretendUnreadQuery { get; } = $"""
        let Chunks = datatable(UserId:string, TranscriptId:string, Kind:string, Chunk:string, Created:datetime, Landed:datetime)[
            'u1', 'before the mark', 'fact', 'a shed', datetime(2026-12-20T11:50:00Z), datetime(2026-12-20T11:50:00Z),
            'u1', 'at the mark', 'fact', 'a shed', datetime(2026-12-20T12:00:00Z), datetime(2026-12-20T12:00:00Z),
            'u1', 'answered later', 'fact', 'a shed', datetime(2026-12-20T11:58:00Z), datetime(2026-12-20T11:58:00Z),
            'u1', 'after the mark', 'fact', 'a shed', datetime(2026-12-20T12:01:00Z), datetime(2026-12-20T12:01:00Z),
            'u1', 'never answered', 'fact', 'a shed', datetime(2026-12-20T12:02:00Z), datetime(2026-12-20T12:02:00Z),
            'u1', 'made alone', 'fact', 'a shed', datetime(2026-12-20T12:02:00Z), datetime(2026-12-20T12:02:00Z),
            'u1', 'chunked again', 'fact', 'a shed', datetime(2026-12-20T11:40:00Z), datetime(2026-12-20T11:40:00Z),
            'u1', 'chunked again', 'fact', 'a shed', datetime(2026-12-20T11:40:00Z), datetime(2026-12-20T12:05:00Z),
            'u2', 'of somebody else', 'fact', 'a shed', datetime(2026-12-20T12:01:00Z), datetime(2026-12-20T12:01:00Z)];
        let Transcripts = datatable(UserId:string, TranscriptId:string, Role:string, Payload:dynamic, Landed:datetime)[
            'u1', 'before the mark', 'Exchange', dynamic(null), datetime(2026-12-20T11:50:00Z), 'u1', 'at the mark', 'Exchange', dynamic(null), datetime(2026-12-20T12:00:00Z),
            'u1', 'answered later', 'Exchange', dynamic(null), datetime(2026-12-20T12:03:00Z), 'u1', 'after the mark', 'Exchange', dynamic(null), datetime(2026-12-20T12:01:00Z),
            'u1', 'made alone', 'Exchange', dynamic(null), datetime(2026-12-20T12:02:00Z), 'u1', 'chunked again', 'Exchange', dynamic(null), datetime(2026-12-20T11:40:00Z),
            'u2', 'of somebody else', 'Exchange', dynamic(null), datetime(2026-12-20T12:01:00Z)];
        let SilverChunks = datatable(UserId:string, SilverId:string, ValidFrom:datetime, TranscriptIds:dynamic)[
            'u1', '{SilverMaking.MarkId}', datetime(2026-12-20T12:00:00Z), dynamic(['at the mark']), 'u1', '{SilverMaking.MarkIdOf("made alone")}', datetime(2026-12-20T12:02:00Z), dynamic(['made alone'])];

        """ + SilverMaking.UnreadQuery("u1").Replace("ingestion_time()", "Landed", StringComparison.Ordinal);

    public static (Outcome Outcome, string Detail) JudgePretendUnread(IReadOnlyList<KustoRow> rows)
    {
        string found = string.Join(", ", rows.Select(row => $"{row.Text("TranscriptId")} of {row.Text("Waiting")}"));
        return found == "after the mark of 2, answered later of 2"
            ? (Outcome.Answered, "the two that landed since the last look, one said before it and answered after, and none read already, never answered or somebody else's")
            : (Outcome.Failed, $"the turns with no Silver yet were found wrong: {found}");
    }

    // The Silver the copy made since a moment, in its own words, so a try shows what the prompts made of a turn a person can check.
    public static string SilverQuery(DateTimeOffset since)
        => $"{ChunkRechunking.CurrentRows} | where UserId == {KustoText.Quote(UserId)} and Rechunked >= {KustoText.Time(since)} and Subject == '' | project Chunk, BronzeKeys, TranscriptIds | order by Chunk asc";

    // Silver Follows Bronze on the copy, turned on for the one turn that tries it and off again, since a turn followed is not left for the learning run.
    public static Call FollowBronze(bool on) => new(ConfigureAnswer.SetEnrichSettingsFunctionName, new JsonObject { ["silverFollowsBronze"] = on ? 1 : 0, ["goldOnSchedule"] = on ? 1 : 0, ["goldNodesOnSchedule"] = on ? 1 : 0, [ConfigureAnswer.PromptKeptKey] = on ? 1 : 0 }, SignedInFrom(OwnerPress.FromPage));

    // The words of that turn said before they are answered, as a chat says them, and what was kept of them: its chunks and its nouns by whose they are, and how many numbers its chunks carry.
    public static Call SayFirst() => new("enrich_prompt", new JsonObject { ["userId"] = UserId, ["channel"] = CostChannels.Automated, ["prompt"] = Joke().Body["prompt"]!.DeepClone() });

    public static string KeptFirstQuery(DateTimeOffset since) => string.Join("\n",
        $"let Kept = toscalar({EveTables.PackedPrompts} | where UserId == {KustoText.Quote(UserId)} and Created >= {KustoText.Time(since)} and isnotempty(TranscriptId) | top 1 by Created desc | project TranscriptId);",
        $"union ({EveTables.Transcripts} | where TranscriptId == Kept | summarize Held = count() by What = 'turns'),",
        $"  ({EveTables.Chunks} | where TranscriptId == Kept | summarize Held = count() by What = strcat('chunks ', Author)),",
        $"  ({EveTables.Chunks} | where TranscriptId == Kept | summarize Held = count_distinct(Write) by What = 'writings'),",
        $"  ({EveTables.Nodes} | where TranscriptId == Kept | summarize Held = count_distinct(NodeId) by What = strcat('nodes ', Author)),",
        // A noun found both as it was said and as the turn landed would stand twice.
        $"  ({EveTables.TranscriptEntities} | where TranscriptId == Kept | summarize Times = count() by Author, Entity, Kind | summarize Held = max(Times) by What = strcat('times ', Author))");

    // Null while it is still to land. Before the answer there is the person's side and no turn; after it one turn, both sides and one writing, each noun once.
    public static (Outcome Outcome, string Detail)? JudgeKeptFirst(IReadOnlyList<KustoRow> rows, bool answered)
    {
        int Held(string what) => rows.Where(row => row.Text("What") == what).Select(row => row.Int("Held")).FirstOrDefault();
        string told = string.Join(", ", rows.Select(row => $"{row.Text("What")} {row.Int("Held")}").Order(StringComparer.Ordinal));
        bool person = Held($"chunks {TranscriptLanes.UserSummaryAuthor}") > 0 && Held($"nodes {TranscriptLanes.UserAuthor}") > 0 && Held($"times {TranscriptLanes.UserAuthor}") > 0;
        if (!answered)
            return !person ? null : Held("turns") == 0 ? (Outcome.Answered, $"what was said was kept before its answer: {told}") : (Outcome.Failed, $"a prompt not answered yet has a turn: {told}");
        return !person || Held("turns") == 0 || Held($"chunks {TranscriptLanes.EveSummaryAuthor}") == 0 || Held($"nodes {TranscriptLanes.EveAuthor}") == 0 ? null
            : Held("turns") == 1 && Held("writings") == 1 && Held($"times {TranscriptLanes.UserAuthor}") == 1 ? (Outcome.Answered, $"its answer joined it: {told}") : (Outcome.Failed, $"a prompt and its answer are not one turn: {told}");
    }

    // Bronze Node on the copy, in use for the one turn that is followed and off again, since it is off until the owner turns it on.
    public static Call NameThings(bool on) => new(PromptTable.SetFunctionName, new JsonObject { [PromptTable.NameField] = ThingPrompts.BronzeNode.Name, [PromptTable.InUseField] = on }, SignedInFrom(OwnerPress.FromPage));

    public const string NamedThing = "biscuit";

    // Judge Edges the same way, and a turn that says one thing outright, asks one and teases one, told while both are on.
    public static Call JudgeEdges(bool on) => new(PromptTable.SetFunctionName, new JsonObject { [PromptTable.NameField] = EdgeMaking.JudgeEdges.Name, [PromptTable.InUseField] = on }, SignedInFrom(OwnerPress.FromPage));

    // Join Edges the same way, and the Gold edge the copy's clock makes of what SayJoins said once its things have Gold nodes.
    public static Call JoinEdges(bool on) => new(PromptTable.SetFunctionName, new JsonObject { [PromptTable.NameField] = GoldEdgeMaking.JoinEdges.Name, [PromptTable.InUseField] = on }, SignedInFrom(OwnerPress.FromPage));

    public static string GoldEdgesQuery(DateTimeOffset since)
        => $"let Named = {EveTables.GoldNodes} | where UserId == {KustoText.Quote(UserId)} | summarize arg_max(Made, Words) by GoldNodeId | project-away Made;\n"
            + $"{EveTables.GoldEdges} | where UserId == {KustoText.Quote(UserId)} and Made >= {KustoText.Time(since)} | summarize arg_max(Made, *) by GoldEdgeId\n"
            + "| join kind=leftouter (Named | project FromGoldNodeId = GoldNodeId, FromWords = Words) on FromGoldNodeId | join kind=leftouter (Named | project ToGoldNodeId = GoldNodeId, ToWords = Words) on ToGoldNodeId | order by FromWords asc, Relation asc";

    // Null while the line between the two things told outright is still to land. It has a name and holds the Silver and the turn it was said in.
    public static (Outcome Outcome, string Detail)? JudgeGoldEdges(int status, string body, IReadOnlyList<KustoRow> rows)
    {
        if ((OutputOf(body) as JsonObject)?[GoldEdgeMaking.ClockName]?.ToString() is { } told && told.Contains("failed", StringComparison.Ordinal))
            return (Outcome.Failed, $"the clock's Gold edges: {told}");
        string Ends(KustoRow row) => $"{row.Text("FromWords")} {row.Text("ToWords")}";
        if (!rows.Any(row => Ends(row).Contains("dana", StringComparison.OrdinalIgnoreCase) && Ends(row).Contains("truck", StringComparison.OrdinalIgnoreCase)))
            return null;
        bool whole = rows.All(row => row.Text("Relation") is { Length: > 0 } && row.Text("FromWords") is { Length: > 0 } && row.Text("ToWords") is { Length: > 0 } && row.Strings("SilverEdgeIds").Count > 0 && row.Strings("BronzeEdgeIds").Count > 0 && row.Strings("TranscriptIds").Count > 0 && row.Time("Said") is not null);
        return (whole ? Outcome.Answered : Outcome.Failed, $"Gold edges: {string.Join(", ", rows.Select(row => $"{row.Text("FromWords")} {(row.Bool("Denied") == true ? BronzeNodeMaking.NotWord : string.Empty)}{row.Text("Relation")} {row.Text("ToWords")} from {row.Strings("SilverEdgeIds").Count}"))}");
    }

    public static Call SayJoins() => new("send_event", new JsonObject
    {
        ["UserId"] = UserId, ["Channel"] = CostChannels.Automated, ["confidence"] = 100, ["UserDisplayName"] = "Pretend Person",
        ["prompt"] = "My sister Dana owns the blue truck, and the truck belongs to her outright. Does Sam still own the canoe? Ha, and my parrot Biscuit runs the bank now, of course.", ["response"] = "Noted.",
    });

    public static string JoinsQuery(DateTimeOffset since)
        => $"union ({EveTables.SilverEdges} | where UserId == {KustoText.Quote(UserId)} and Made >= {KustoText.Time(since)} | summarize arg_max(Made, *) by SilverEdgeId),\n"
            + $"  ({EveTables.PromptSteps} | where UserId == {KustoText.Quote(UserId)} and Made >= {KustoText.Time(since)} and Tier == '{NodeTiers.SilverEdgeTier}' | project Prompt, Took = tolong(Milliseconds))\n| order by SourceId asc, TargetId asc, Type asc";

    // Null while none has landed, or what the prompts did has not, which Statistics reads just after. What was said outright stands between two Silver nodes, and nothing that was only asked or teased does; whether Bronze gave those two at all is its model's to say.
    public static (Outcome Outcome, string Detail)? JudgeJoins(IReadOnlyList<KustoRow> landed)
    {
        var steps = landed.Where(row => row.Text("Prompt") is { Length: > 0 }).ToList();
        var rows = landed.Except(steps).ToList();
        if (rows.Count == 0 || steps.All(step => step.Number("Took") is null))
            return null;
        bool Has(KustoRow row, string word) => $"{row.Text("SourceId")} {row.Text("TargetId")}".Contains(word, StringComparison.OrdinalIgnoreCase);
        var standing = rows.Where(row => row.Bool("IsCurrent") == true).ToList();
        bool right = standing.Any(row => Has(row, "dana") && Has(row, "truck")) && !standing.Any(row => Has(row, "canoe") || Has(row, "bank"))
            && rows.All(row => row.Strings("BronzeEdgeIds").Count > 0 && row.Strings("TranscriptIds").Count > 0 && (row.Bool("IsCurrent") == true ? row.Text("FromNodeId") is { Length: > 0 } && row.Text("ToNodeId") is { Length: > 0 } : row.Text("Reason") is { Length: > 0 }));
        return (right ? Outcome.Answered : Outcome.Failed, $"Silver edges by {string.Join(" and ", steps.Select(step => $"{step.Text("Prompt")} in {step.Number("Took"):0} ms"))}: " + string.Join(", ", rows.Select(row => $"{row.Text("SourceId")} {(row.Bool("Denied") == true ? BronzeNodeMaking.NotWord : string.Empty)}{row.Text("Type")} {row.Text("TargetId")}"
            + (row.Bool("IsCurrent") == true ? $" from {row.Strings("BronzeEdgeIds").Count}" : $" turned down, {row.Text("Reason")}"))));
    }

    // What that prompt made of the turn, from the tables themselves, since a row whose fields missed its columns lands empty and says nothing.
    public static string NamedQuery(DateTimeOffset since)
    {
        string mine = $"where UserId == {KustoText.Quote(UserId)} and Created >= {KustoText.Time(since)}";
        return string.Join("\n",
            $"union ({EveTables.BronzeNodes} | {mine} | project What = 'node', Author, Source = NodeId, Verb = TypeId, Target = '', Model, Write),",
            $"  ({EveTables.BronzeEdges} | {mine} | project What = 'edge', Author, Source = SourceId, Verb = strcat(Kind, iff(Denied, ' not ', ' '), Type), Target = TargetId, Model, Write),",
            $"  ({EveTables.PromptSteps} | where UserId == {KustoText.Quote(UserId)} and Made >= {KustoText.Time(since)} and Tier == '{PromptTable.BronzeNode.Name}' | project What = 'step', Author = '', Source = Outcome, Verb = tostring(array_length(Words)), Target = '', Model = '', Write = tolong(Milliseconds))",
            "| order by What asc, Source asc");
    }

    // Null while a node or the prompt's step is still to land. The person's side alone is read, and both ends of every join are nodes of it.
    public static (Outcome Outcome, string Detail)? JudgeNamed(IReadOnlyList<KustoRow> rows)
    {
        List<KustoRow> Of(string what) => rows.Where(row => row.Text("What") == what).ToList();
        var (nodes, edges, steps) = (Of("node"), Of("edge"), Of("step"));
        if (nodes.Count == 0 || steps.Count == 0)
            return steps.Any(step => step.Text("Source") == PromptSteps.Unread) ? (Outcome.Failed, "the Bronze Node prompt's reply was not read") : null;
        var ids = nodes.Select(node => node.Text("Source") ?? string.Empty).ToHashSet(StringComparer.Ordinal);
        bool whole = nodes.Concat(edges).All(row => row.Text("Author") == TranscriptLanes.UserAuthor && row.Text("Verb") is { Length: > 0 } && row.Text("Model") is { Length: > 0 } && row.Number("Write") > 0)
            && ids.Any(id => id.Contains(NamedThing, StringComparison.Ordinal)) && edges.All(edge => ids.Contains(edge.Text("Source") ?? string.Empty) && ids.Contains(edge.Text("Target") ?? string.Empty));
        return (whole ? Outcome.Answered : Outcome.Failed, $"named by the Bronze Node prompt in {string.Join(", ", steps.Select(step => $"{step.Number("Write"):0} ms"))}: {string.Join(", ", nodes.Select(node => $"{node.Text("Source")} {node.Text("Verb")}"))}; joined: "
            + string.Join(", ", edges.Select(edge => $"{edge.Text("Source")} {edge.Text("Verb")} {edge.Text("Target")}").DefaultIfEmpty("none")));
    }

    // What the clock kept since: the look backs, and each Gold node by its name.
    public static string ClockedQuery(DateTimeOffset since)
        => $"union ({EveTables.GoldComparisons} | where UserId == {KustoText.Quote(UserId)} and Compared >= {KustoText.Time(since)} | summarize Looks = count()),\n  ({EveTables.GoldNodes} | where UserId == {KustoText.Quote(UserId)} and Made >= {KustoText.Time(since)} | distinct Node = Words)";

    // A tick of the copy's clock, as Data Factory calls it, for the Gold it makes of what was just followed.
    public static Call Tick() => new("run_waiting_jobs", new JsonObject(), SignedInFrom(OwnerPress.FromPage));

    // Null while nothing was looked back from. The copy's own clock may have got there first, so what is kept is read and not only what the tick answered.
    public static (Outcome Outcome, string Detail)? JudgeClockedGold(int status, string body, IReadOnlyList<KustoRow> kept)
    {
        if (status != 200)
            return (Outcome.Failed, $"the clock answered {status}: {OneLine(body)}");
        string told = string.Join("; ", new[] { GoldMaking.ToolName, NodeMaking.GoldFunctionName }.Select(tool => (OutputOf(body) as JsonObject)?[tool]?.ToString()).OfType<string>());
        return told.Contains("failed", StringComparison.Ordinal) ? (Outcome.Failed, $"the clock's Gold: {told}")
            : kept.Any(row => row.Number("Looks") > 0) && kept.Any(row => row.Text("Node") is { Length: > 0 })
                ? (Outcome.Answered, $"the clock's Gold: {(told.Length > 0 ? told : "made on an earlier tick")}; nodes {string.Join(", ", kept.Select(row => row.Text("Node")).OfType<string>().Where(node => node.Length > 0))}") : null;
    }

    // Why the clock made nothing is in the copy's own Logs and nowhere else.
    public static string NewestErrorQuery(DateTimeOffset since)
        => $"{EveTables.Logs} | where Timestamp >= {KustoText.Time(since)} and Level == {KustoText.Quote(LogLevels.Error)} | top 1 by Timestamp desc | project Message";

    public static string NothingClocked(int status, string body, IReadOnlyList<KustoRow> errors)
        => $"the clock looked back from none of its Silver; its last tick answered {status}: {OneLine(body)}; "
            + (errors.Count > 0 ? $"the newest error in the copy's Logs: {OneLine(errors[0].Text("Message"))}" : "no error in the copy's Logs since the turn was told");

    // What follow_bronze said of the turns it followed, and the nodes it kept of them.
    public static string FollowedLinesQuery(DateTimeOffset since)
        => $"{EveTables.Logs} | where Timestamp >= {KustoText.Time(since)} and Message startswith {KustoText.Quote(SilverMaking.FollowFunctionName + ": turn")} | project Level, Message";

    public static string FollowedNodesQuery(DateTimeOffset since)
        => $"{EveTables.SilverNodes} | where UserId == {KustoText.Quote(UserId)} and Made >= {KustoText.Time(since)} | summarize arg_max(Made, *) by SilverNodeId | project Words, Type, BronzeNodeIds, ChunkIds, TranscriptIds";

    // What each prompt did to them, read back in the order a turn's are, since a row whose fields missed its columns lands empty and says nothing.
    public static string FollowedStepsQuery(DateTimeOffset since)
        => $"{EveTables.PromptSteps} | where UserId == {KustoText.Quote(UserId)} and Made >= {KustoText.Time(since)}{PromptSteps.InOrder}";

    // Null while the line, a node or any tier's steps are still to land.
    public static (Outcome Outcome, string Detail)? JudgeFollowed(IReadOnlyList<KustoRow> lines, IReadOnlyList<KustoRow> nodes, IReadOnlyList<KustoRow> stepRows)
    {
        string said = OneLine(string.Join(" / ", lines.Select(row => row.Text("Message"))));
        if (lines.Any(row => row.Text("Level") == LogLevels.Error))
            return (Outcome.Failed, $"a turn was not followed whole: {said}");
        var steps = stepRows.Select(PromptSteps.Read).ToList();
        if (lines.Count == 0 || nodes.Count == 0 || new[] { PromptTable.BronzeChunk, PromptTable.SilverChunk, PromptTable.SilverNode }.Any(tier => steps.All(step => step.Tier != tier.Name)))
            return null;
        string did = string.Join(", ", steps.Select(step => $"{step.Prompt} {step.Outcome}{(step.Outcome == PromptSteps.Dropped && step.Tier == PromptTable.SilverChunk.Name ? $" with {step.BronzeKeys.Count} Bronze" : string.Empty)}{(step.Words.Count > 0 ? $" [{string.Join(", ", step.Words.Select(word => $"{word.Text} {word.Outcome}"))}]" : string.Empty)}"));
        bool whole = steps.All(step => step.Outcome.Length > 0 && step.Asked is { Milliseconds: > 0 } && step.Place > 0 && step.TranscriptIds.Count > 0 && (step.Tier != PromptTable.SilverNode.Name || step.Words.All(word => word.Text.Length > 0 && word.Outcome.Length > 0) && step.Words.Count > 0));
        string kept = string.Join(", ", nodes.Select(row => $"{row.Text("Words")} {row.Text("Type")} [{row.Strings("BronzeNodeIds").Count} Bronze, {row.Strings("ChunkIds").Count} chunks]"));
        return (whole && nodes.All(row => row.Strings("BronzeNodeIds").Count > 0 && row.Strings("TranscriptIds").Count > 0) ? Outcome.Answered : Outcome.Failed, $"{nodes.Count} Silver nodes made by themselves: {kept}; {steps.Count} steps, {steps.Count(step => step.Asked is not null)} of them timed: {did}; {said}");
    }

    // The newest turn as the page draws it, whose averages are the only thing that runs BoxTimes.AverageQuery.
    public static Call DrawTimes() => new(TranscriptTurnView.FunctionName, new JsonObject { ["userId"] = UserId, [TurnMade.Asked] = true });

    // A read that fails is said in Logs and drawn as not timed, so a try that looked at the turn alone would pass it.
    public static (Outcome Outcome, string Detail) JudgeTimes(int status, string body)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;
        var averages = (OutputOf(body) as JsonObject)?[BoxTimes.AverageField] as JsonObject;
        var missing = BoxTimes.Steps.Select(step => step.Name).Append(BoxTimes.Response).Where(name => name is not (BoxTimes.Match or BoxTimes.TinNode) && averages?[name] is null).ToList();
        string told = $"the average times of a drawn turn, {averages?.ToJsonString() ?? "none"}";
        return missing.Count > 0 ? (Outcome.Failed, $"{told}, without {string.Join(", ", missing)}") : (Outcome.Answered, told);
    }

    // What Statistics draws, which nothing else on a try runs. A copy's own earlier days are what it reads, and one just made has none.
    public static Call AverageTurns() => new(TurnAverages.FunctionName, new JsonObject { ["userId"] = UserId });

    public static (Outcome Outcome, string Detail) JudgeAverages(int status, string body)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;
        return JudgeAverages(OutputOf(body), [TurnAverages.Prompts, "parse", "closest", "kept", "instructions", TurnAverages.TimeOf("query"), "bronzeChunks", "bronzeNodes"]);
    }

    // The same through tomorrow's midnight, so what this try itself said is in it: a turn has kept some of them only lately.
    // Asked afresh, or a day's second try reads the first one's answer and proves nothing.
    public static string AveragesOfTodayQuery(DateTimeOffset now) => TurnAverages.Query(UserId, now.AddDays(1), null).Replace(TurnAverages.KeptADay, string.Empty, StringComparison.Ordinal);

    public static (Outcome Outcome, string Detail) JudgeAveragesOfToday(IReadOnlyList<KustoRow> rows) => JudgeAverages(TurnAverages.Of(rows), TurnAverages.Names.Where(name => !name.StartsWith("gold", StringComparison.Ordinal) && !NotOnACopy.Contains(name, StringComparer.Ordinal)));

    // Kept only where recall goes through nodes, the lexicons are there to spell by and Tin Node is on, and a copy has none of them, so these are read from two made-up turns: one of two questions with everything in it, one of nothing.
    private static readonly string[] NotOnACopy = ["corrected", "match", "matchGold", "matchSilver", "matchBronze", "pull", TurnAverages.TinNamed, TurnAverages.TinLed, TurnAverages.TinLate, TurnAverages.TimeOf(BoxTimes.TinNode), TurnAverages.TimeOf(BoxTimes.Match), TurnAverages.BronzeTurnedDown];
    private const string PretendUser = "somebody-made-up";

    public static string PretendAveragesQuery(DateTimeOffset now)
    {
        var path = new RecallPath([new PathWord("shed", [new PathNode("shed", ChunkTiers.Silver, 1), new PathNode("barn", ChunkTiers.Bronze, 0.8)])],
            [new PathPull("shed", ChunkTiers.Silver, [new PathChunk("k1", ChunkTiers.Silver, "The \"shed\" is green", 0.8)], 9), new PathPull("barn", ChunkTiers.Bronze, [], 1)]);
        string whole = string.Join("\n", $"{PackedInstructions.Label}Be brief.{PackedInstructions.Separator}Say why.", "Prompt Chunk 1: Is the shed green?", "Prompt Chunk 2: Is the barn?",
            "Memory 1, a saved statement: score 0.8000, from its meaning", "Memory 2, a saved statement: score 0.6000, from its words", "Memory 3, a past conversation: score 0.5000, from its words",
            "Not packed, the next 1:", "  0.4000, a saved statement from December 1: \"The barn is red\"; meaning 0.4000; under the 0.5 bar", "Took 900 ms", "• name things: 400 ms (1–401)", "• match nodes: 200 ms (1–201)", "• query chunks: 600 ms (201–801)",
            $"• {PromptCorrection.CorrectedLabel}: Is the shed green? Is the barn?", $"• {PromptCorrection.WordsLabel}: teh{PromptCorrection.Arrow}the", $"• {RecallPath.Label}: {path.Line()}", "• nouns: shed | barn", "• locations: oslo (city)");
        string nothing = string.Join("\n", "Hello", "Took 200 ms", "• name things: 1500 ms (1–1501)", $"• {TinNaming.StoodLabel}: it took longer than 1.5 s", "• query chunks: 100 ms (1–101)", $"• {PromptCorrection.CorrectedLabel}: {PromptCorrection.NoChanges}");
        string rows = $"let {EveTables.PackedPrompts} = datatable(UserId:string, Prompt:string, PackedPrompt:string, Created:datetime) [{string.Join(", ", new[] { whole, nothing }.Select(text => $"{KustoText.Quote(PretendUser)}, 'Is the shed green?', {KustoText.Quote(text)}, {KustoText.Time(text == whole ? now : now.AddSeconds(-5))}"))}];\n";
        // One making of each: a prompt whose one answer made two, its second step delivered twice, one asked while that was at work and again long after it that changed one of two, one that left out a word of two with no clock kept, and one told by its runs.
        const string words = """[{"Outcome":"No Thing"},{"Outcome":"Thing"}]""", joined = """[{"Outcome":"Passed"},{"Outcome":"Joined"}]""";
        var steps = new (string Tier, int Step, string Prompt, string Outcome, int After, int? Milliseconds, string Words)[]
        {
            (PromptTable.BronzeChunk.Name, 1, "First", PromptSteps.Added, 0, 2000, "[]"), (PromptTable.BronzeChunk.Name, 2, "First", PromptSteps.Added, 0, 2000, "[]"), (PromptTable.BronzeChunk.Name, 2, "First", PromptSteps.Added, 0, 2000, "[]"),
            (PromptTable.BronzeChunk.Name, 3, "Second", PromptSteps.Passed, 1, 500, "[]"), (PromptTable.BronzeChunk.Name, 4, "Second", PromptSteps.Changed, 60, 500, "[]"),
            (PromptTable.SilverNode.Name, 1, "Judge", PromptSteps.Dropped, 0, null, words), (PromptTable.GoldNode.Name, 1, "Join", PromptSteps.Joined, 0, 900, joined),
        };
        rows += $"let {EveTables.PromptSteps} = datatable(UserId:string, Made:datetime, Tier:string, Step:int, Prompt:string, Outcome:string, AskedAt:datetime, Milliseconds:int, Words:dynamic, MemoryId:string, After:string) ["
            + string.Join(", ", steps.Select(step => $"{KustoText.Quote(PretendUser)}, {KustoText.Time(now)}, {KustoText.Quote(step.Tier)}, {KustoText.Int(step.Step)}, {KustoText.Quote(step.Prompt)}, {KustoText.Quote(step.Outcome)}, "
                + $"{(step.Milliseconds is null ? "datetime(null)" : KustoText.Time(now.AddSeconds(step.After)))}, {(step.Milliseconds is { } took ? KustoText.Int(took) : "int(null)")}, dynamic({step.Words}), '', ''")) + "];\n";
        // Four lines of one turn: one turned down, one turned down and then let back, and two nobody spoke of. Made-up rows were never taken in, so when they were said stands in for it.
        string line(int place) => $"{KustoText.Quote(PretendUser)}, 't1', '{TranscriptLanes.UserSummaryAuthor}', {KustoText.Int(place)}, 'line {place}', {KustoText.Time(now)}";
        string read(int place, string reason, int minute) => $"{KustoText.Quote(PretendUser)}, dynamic(['t1|{TranscriptLanes.UserSummaryAuthor}|{place}']), 'line {place}', '{reason}', {KustoText.Time(now.AddMinutes(minute))}";
        rows += $"let {EveTables.Chunks} = datatable(UserId:string, TranscriptId:string, Author:string, Position:int, Chunk:string, Created:datetime) [{string.Join(", ", Enumerable.Range(0, 4).Select(line))}];\n"
            + $"let {EveTables.SilverQuarantine} = datatable(UserId:string, BronzeKeys:dynamic, Chunk:string, Reason:string, Rechunked:datetime) [{read(0, TurnedDownLines.Dropped, 1)}, {read(1, TurnedDownLines.Dropped, 1)}, {read(1, TurnedDownLines.Stands, 2)}];\n";
        // The first of the two, answered four seconds after the later of two Packed Prompts made for its words, and one nothing was packed for.
        rows += $"let {EveTables.Transcripts} = datatable(TranscriptId:string, UserId:string, Prompt:string, Payload:dynamic, Timestamp:datetime) [{string.Join(", ", new[] { ("t1", "Is the shed green? ", 4), ("t2", "Is the barn?", 9) }
            .Select(turn => $"'{turn.Item1}', {KustoText.Quote(PretendUser)}, {KustoText.Quote(turn.Item2)}, dynamic({{\"Confidence\":90}}), {KustoText.Time(now.AddSeconds(turn.Item3))}"))}];\n";
        string query = TurnAverages.Query(PretendUser, now.AddDays(1), null).Replace("extend Written = ingestion_time()", "extend Written = Created", StringComparison.Ordinal).Replace("min(ingestion_time())", "min(Timestamp)", StringComparison.Ordinal);
        return query.Insert(query.IndexOf('\n', StringComparison.Ordinal) + 1, rows);
    }

    // What they come to, by hand.
    public const string PretendAverages = "Bronze Chunk|First|Ms 2000, Bronze Chunk|First|changed 0, Bronze Chunk|First|leftOut 0, Bronze Chunk|First|made 2, "
        + "Bronze Chunk|Second|Ms 500, Bronze Chunk|Second|changed 50, Bronze Chunk|Second|leftOut 0, Bronze Chunk|Second|made 0, Gold Node|Join|Ms 900, Gold Node|Join|changed 100, Gold Node|Join|leftOut 0, Gold Node|Join|made 0, "
        + "Silver Node|Judge|changed 0, Silver Node|Judge|leftOut 50, Silver Node|Judge|made 0, bronzeChunkMs 2500, bronzeChunks 4, bronzeTurnedDown 25, closest 0.8, confidence 90, corrected 50, goldNodeMs 900, instructions 1, kept 1, match 2, matchBronze 1, matchGold 0, matchMs 200, matchSilver 1, memories 1.5, missed 0.5, parse 1.5, passed 0.7, prompts 2, pull 10, queryMs 350, responseMs 4000, scored 0.6, split 1.5, tinLate 50, tinLed 1, tinNamed 3, tinNodeMs 950";

    public static (Outcome Outcome, string Detail) JudgePretendAverages(IReadOnlyList<KustoRow> rows)
    {
        string read = Said(TurnAverages.Of(rows)["averages"] as JsonObject ?? []);
        return read == PretendAverages ? (Outcome.Answered, "two made-up turns, four prompts' steps, and four lines with one turned down, come to what they hold") : (Outcome.Failed, $"two made-up turns came to {read} and not {PretendAverages}");
    }

    private static string Said(IEnumerable<KeyValuePair<string, JsonNode?>> averages) => string.Join(", ", averages.Select(each => $"{each.Key} {each.Value?["average"]}"));

    private static (Outcome Outcome, string Detail) JudgeAverages(JsonNode? output, IEnumerable<string> names)
    {
        if (output is not JsonObject told || told["days"] is not JsonArray days || told["averages"] is not JsonObject averages)
            return (Outcome.Failed, "the averages came back in no shape the page reads");
        if (days.Count == 0)
            return (Outcome.Answered, "no whole day of turns to average yet");
        var missing = names.Where(name => averages[name] is null).ToList();
        string said = $"{days.Count} days averaged: {Said(averages)}";
        return missing.Count > 0 ? (Outcome.Failed, $"{said}; without {string.Join(", ", missing)}") : (Outcome.Answered, said);
    }

    // What follow_bronze runs, by file.
    private static readonly string[] FollowingFiles = ["BronzeSteps.cs", "BronzeNodeMaking.cs", "MakeBronzeNodes.cs", "ThingPrompts.cs", "SilverFunctions.cs", "SilverTools.cs", "SilverMaking.cs", "NodeTools.cs", "NodeMaking.cs", "NodeJudging.cs", "TurnClaims.cs", "TurnsSaid.cs", "PromptsKept.cs", "TranscribeEntryPoints.cs", "KeptList.cs", "PromptSteps.cs", "BoxTimes.cs", "TurnAverages.cs"];

    // Made-up memories again: of those written since the clock was given Gold to make, only the ones in no Gold, not looked back from since, or once in vain while a Gold wanted two, and not let go, one that has failed behind the rest.
    public static string PretendDueQuery => PretendMemories + GoldMaking.DueQuery("u1", new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero), new GoldMaking.Failed(["s3"], ["s5"], []));

    public static (Outcome Outcome, string Detail) JudgePretendDue(IReadOnlyList<KustoRow> rows)
    {
        string due = string.Join(", ", rows.Select(row => row.Text("Chunk")));
        return (due == "what eve said, the one looked back from, written again since compared, written again since married" ? Outcome.Answered : Outcome.Failed, $"due by the clock: {due}");
    }

    // Whether this try follows a turn: for a change to what follows one, or one whose files are not known, since it adds minutes.
    public static bool Follows(string? changedFiles) => string.IsNullOrWhiteSpace(changedFiles) || Touches(changedFiles, FollowingFiles);

    private static bool Touches(string changedFiles, IReadOnlyList<string> files)
        => changedFiles.Split('\n', StringSplitOptions.TrimEntries).Any(file => files.Contains(file[(file.LastIndexOf('/') + 1)..], StringComparer.Ordinal));

    // What make_gold_chunks runs, by file; only a change to it is tried, since each look back is a model's call or two.
    private static readonly string[] GoldFiles = ["GoldFunctions.cs", "GoldTools.cs", "GoldMaking.cs", "NodeTools.cs", "NodeMaking.cs"];

    public static bool Marries(string? changedFiles) => string.IsNullOrWhiteSpace(changedFiles) || Touches(changedFiles, GoldFiles);

    // The standing person tells of one parrot on every try and so has many memories that say the same; only those are married, so no Gold is made of what another check asks for.
    public static string ToMarryQuery { get; } = $"{GoldMaking.Held(UserId)}\nHeld | where Tier == '{GoldMaking.Silver}' and Chunk has 'Biscuit' | top 3 by Made desc | project MemoryId";

    // Each Gold Chunk prompt as the page saves it, with the code's words and turned on, since a copy keeps the first it was given and nobody presses there.
    public static IReadOnlyList<Call> UseGoldPrompts { get; } = GoldMaking.Prompts.Select(each => new Call(PromptTable.SetFunctionName,
        new JsonObject { [PromptTable.NameField] = each.Prompt.Name, [PromptTable.WordsField] = each.Prompt.Words, [PromptTable.InUseField] = true, [PromptTable.ReadsField] = each.Prompt.Reads, [PromptTable.BecauseField] = "A try of the code's own words" }, SignedInFrom(OwnerPress.FromPage))).ToList();

    // Null when it is in use with those words, whether or not that had to be saved.
    public static string? NotInUse(int status, string body)
        => (OutputOf(body) as JsonObject)?["saved"]?.ToString() == "true" || (OutputOf(body) as JsonObject)?["message"]?.ToString().Contains("already says this", StringComparison.Ordinal) == true ? null : $"{status}, {OneLine(body)}";

    public static Call MakeGold(IEnumerable<string> silverIds) => new(GoldMaking.ToolName, new JsonObject { ["userId"] = UserId, [GoldMaking.SilverField] = new JsonArray(silverIds.Select(id => (JsonNode?)id).ToArray()), [GoldMaking.KeepField] = true });

    // What was kept since: how many look backs, and each current Gold with how much of the Silver behind it is still offered beside it.
    public static string GoldKeptQuery(DateTimeOffset since)
        => string.Join("\n", GoldMaking.Held(UserId),
            $"let Offered = toscalar(Held | where Tier == '{GoldMaking.Silver}' | summarize make_set(MemoryId));",
            $"union ({EveTables.GoldComparisons} | where UserId == {KustoText.Quote(UserId)} and Compared >= {KustoText.Time(since)} | summarize Looks = count()),",
            $"  (Golds | where Married and Distilled >= {KustoText.Time(since)} | project GoldId, Chunk, SilverIds, ChunkKeys, TranscriptIds, StillOffered = array_length(set_intersect(SilverIds, Offered)))");

    // Null while a look back or a Gold the call says it kept is still to land.
    public static (Outcome Outcome, string Detail)? JudgeGoldKept(string body, IReadOnlyList<KustoRow> rows)
    {
        var looked = (OutputOf(body)?["memories"] as JsonArray ?? []).Where(memory => memory?["near"] is JsonArray { Count: > 0 }).ToList();
        var made = looked.Select(memory => memory!["gold"]).OfType<JsonObject>().ToList();
        var taken = made.SelectMany(gold => (gold["goldIds"] as JsonArray ?? []).Select(id => id?.ToString() ?? string.Empty)).ToHashSet(StringComparer.Ordinal);
        var standing = made.Select(gold => gold["id"]?.ToString() ?? string.Empty).Distinct(StringComparer.Ordinal).Where(id => !taken.Contains(id)).ToList();
        var kept = rows.Where(row => row.Text("GoldId") is { Length: > 0 }).ToList();
        double looks = rows.Select(row => row.Number("Looks")).FirstOrDefault(count => count is not null) ?? 0;
        if (looks < looked.Count || standing.Any(id => kept.All(row => row.Text("GoldId") != id)))
            return null;
        bool whole = kept.Select(row => row.Text("GoldId")).Distinct(StringComparer.Ordinal).Count() == kept.Count && !kept.Any(row => taken.Contains(row.Text("GoldId") ?? string.Empty))
            && kept.All(row => row.Strings("SilverIds").Count > 0 && row.Strings("ChunkKeys").Count > 0 && row.Strings("TranscriptIds").Count > 0 && row.Number("StillOffered") == 0);
        return (whole ? Outcome.Answered : Outcome.Failed,
            $"{looks} look backs kept, {kept.Count} Gold: {string.Join(" / ", kept.Select(row => $"{OneLine(row.Text("Chunk") ?? string.Empty)} [{row.Strings("SilverIds").Count} Silver, {row.Strings("ChunkKeys").Count} Bronze, {row.Strings("TranscriptIds").Count} turns, {row.Number("StillOffered")} still offered]"))}");
    }

    private static readonly string TakenDistilled = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("perch|distilled and taken"))).ToLowerInvariant();

    // Made-up memories in place of the tables, each named for what it is and all with one vector, so a real cluster says which are looked back over.
    private static string PretendMemories { get; } = $"""
        let SilverChunks = datatable(UserId:string, SilverId:string, Subject:string, Chunk:string, Kind:string, BronzeKeys:dynamic, TranscriptIds:dynamic, ValidFrom:datetime, IsCurrent:bool, Rechunked:datetime)[
            'u1', 's1', '', 'the one looked back from', 'fact', dynamic(['b1']), dynamic(['t1']), datetime(2026-12-10), true, datetime(2026-12-10),
            'u1', 's2', '', 'in a Gold', 'fact', dynamic(['b2']), dynamic(['t2']), datetime(2026-12-01), true, datetime(2026-12-01),
            'u1', 's3', '', 'compared before', 'fact', dynamic(['b3']), dynamic(['t3']), datetime(2026-12-02), true, datetime(2026-12-02),
            'u1', 's4', '', 'written again since compared', 'fact', dynamic(['b4']), dynamic(['t4']), datetime(2026-12-02), true, datetime(2026-12-12),
            'u1', 's5', '', 'written again since married', 'fact', dynamic(['b5']), dynamic(['t5']), datetime(2026-12-02), true, datetime(2026-12-06),
            'u1', 's6', '', 'its Gold erased', 'fact', dynamic(['b6']), dynamic(['t6']), datetime(2026-12-02), true, datetime(2026-12-02),
            'u1', 's8', '', 'what eve said', 'fact', dynamic(['t10|EveSummary|0']), dynamic(['t10']), datetime(2026-12-02), true, datetime(2026-12-02),
            'u1', 's9', '', 'what both said', 'fact', dynamic(['t10|UserSummary|0', 't10|EveSummary|0']), dynamic(['t10']), datetime(2026-12-02), true, datetime(2026-12-02),
            'u1', 's10', '', 'looked back from twice', 'fact', dynamic(['b10']), dynamic(['t10']), datetime(2026-12-02), true, datetime(2026-12-02),
            'u1', 's11', '', 'turned down by its person', 'fact', dynamic(['b11']), dynamic(['t11']), datetime(2026-12-02), true, datetime(2026-12-02),
            'u2', 's7', '', 'somebody else', 'fact', dynamic(['b7']), dynamic(['t7']), datetime(2026-12-02), true, datetime(2026-12-02)];
        let GoldChunks = datatable(UserId:string, Subject:string, Chunk:string, Kind:string, FirstSaid:datetime, LastSaid:datetime, TranscriptIds:dynamic, ChunkKeys:dynamic, Distilled:datetime, SilverIds:dynamic, GoldId:string, GoldIds:dynamic, IsCurrent:bool, Topic:string)[
            'u1', '', 'first version', 'fact', datetime(2026-12-01), datetime(2026-12-02), dynamic(['t2']), dynamic(['b2']), datetime(2026-12-04), dynamic(['s2']), 'g1', dynamic([]), true, '',
            'u1', '', 'second version', 'fact', datetime(2026-12-01), datetime(2026-12-02), dynamic(['t2', 't5']), dynamic(['b2', 'b5']), datetime(2026-12-05), dynamic(['s2', 's5']), 'g1', dynamic([]), true, '',
            'u1', '', 'taken into another', 'fact', datetime(2026-12-01), datetime(2026-12-01), dynamic(['t2']), dynamic(['b2']), datetime(2026-12-03), dynamic([]), 'g2', dynamic([]), true, '',
            'u1', '', 'taken into another', 'fact', datetime(2026-12-01), datetime(2026-12-01), dynamic(['t2']), dynamic(['b2']), datetime(2026-12-05), dynamic([]), 'g2', dynamic([]), false, '',
            'u1', '', 'ended and made again', 'fact', datetime(2026-12-01), datetime(2026-12-01), dynamic(['t8']), dynamic(['b8']), datetime(2026-12-03), dynamic([]), 'g3', dynamic([]), false, '',
            'u1', '', 'ended and made again', 'fact', datetime(2026-12-01), datetime(2026-12-01), dynamic(['t8']), dynamic(['b8']), datetime(2026-12-06), dynamic([]), 'g3', dynamic([]), true, '',
            'u1', 'boat', 'distilled', 'fact', datetime(2026-12-01), datetime(2026-12-01), dynamic(['t9']), dynamic(['b9']), datetime(2026-12-01), dynamic(null), '', dynamic(null), bool(null), '',
            'u1', 'perch', 'distilled and taken', 'fact', datetime(2026-12-01), datetime(2026-12-01), dynamic(['t9']), dynamic(['b9']), datetime(2026-12-01), dynamic(null), '', dynamic(null), bool(null), '',
            'u1', '', 'distilled and taken', 'fact', datetime(2026-12-01), datetime(2026-12-01), dynamic(['t9']), dynamic(['b9']), datetime(2026-12-05), dynamic([]), '{TakenDistilled}', dynamic([]), false, '',
            'u1', 'rex', 'called rex before', 'fact', datetime(2026-12-01), datetime(2026-12-01), dynamic(['t9']), dynamic(['b9']), datetime(2026-12-01), dynamic([]), 'g4', dynamic([]), true, 'looks',
            'u1', 'Rex', 'called Rex now', 'fact', datetime(2026-12-01), datetime(2026-12-01), dynamic(['t9']), dynamic(['b9']), datetime(2026-12-02), dynamic([]), 'g4', dynamic([]), true, 'looks',
            'u1', 'Rex', 'a Gold of what eve said', 'fact', datetime(2026-12-01), datetime(2026-12-01), dynamic(['t9']), dynamic(['t9|EveSummary|0']), datetime(2026-12-02), dynamic([]), 'g5', dynamic([]), true, 'looks'];
        let SilverQuarantine = datatable(UserId:string, BronzeKeys:dynamic, Chunk:string, Reason:string, Rechunked:datetime)['u1', dynamic(['b11']), 'turned down by its person', '{MemoryThumbs.Down}, {ChunkTiers.Silver}', datetime(2026-12-03),
            'u2', dynamic(['b2']), 'second version', '{MemoryThumbs.Down}, {ChunkTiers.Gold}', datetime(2026-12-06)];
        let GoldComparisons = datatable(UserId:string, MemoryId:string, NearIds:dynamic, GoldId:string, Compared:datetime)[
            'u1', 's1', dynamic(['s3', 's4']), '', datetime(2026-12-11), 'u1', 's6', dynamic(['s1']), 'gone', datetime(2026-12-11),
            'u1', 's10', dynamic(['s1']), '', datetime(2026-12-11), 'u1', 's10', dynamic(['s1']), '', datetime(2026-12-12)];
        let EntityVectors = union (SilverChunks | project Chunk), (GoldChunks | project Chunk) | distinct Chunk | project Entity = Chunk, Embedding = dynamic([1.0, 0.0]), Created = datetime(2026-12-12);

        """;

    public static string PretendGoldQuery { get; } = PretendMemories + GoldMaking.NearQuery("u1", "s1", again: false);

    private static readonly IReadOnlyList<string> LookedBackOver = ["called Rex now", "distilled", "ended and made again", "its Gold erased", "second version", "written again since compared", "written again since married"];

    public static (Outcome Outcome, string Detail) JudgePretendGold(IReadOnlyList<KustoRow> rows)
    {
        var found = rows.Select(row => row.Text("Chunk") ?? string.Empty).Order(StringComparer.Ordinal).ToList();
        return (found.SequenceEqual(LookedBackOver) ? Outcome.Answered : Outcome.Failed, $"looked back over: {string.Join(", ", found)}");
    }

    // Whether two memories are one is a model's to say, so it is told and not judged: what fails is a call that could not be made or read, or no memory with another close to it.
    public static (Outcome Outcome, string Detail) JudgeGold(int status, string body)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;
        var output = OutputOf(body);
        var each = (output?["memories"] as JsonArray ?? []).Select(memory => (Near: (memory?["near"] as JsonArray)?.Count ?? 0, Steps: (memory?["steps"] as JsonArray)?.Count ?? 0, Says: memory?["message"]?.ToString() ?? string.Empty,
            Gold: memory?["gold"] is JsonObject gold ? $"{OneLine(gold["memory"]?.ToString() ?? string.Empty)} [{gold["subject"]}, {gold["topic"]}{((memory["near"] as JsonArray)?.Any(near => near?["id"]?.ToString() == gold["id"]?.ToString()) == true ? ", its next version" : string.Empty)}]" : null)).ToList();
        string told = $"{output?["message"]}: {string.Join(" / ", each.Select(memory => $"{memory.Near} close, {memory.Says}{(memory.Gold is null ? string.Empty : $": {memory.Gold}")}"))}";
        // What each prompt replied, since one that is not followed shows nowhere else.
        told += string.Concat((output?["memories"] as JsonArray ?? []).Select((memory, at) => $"\n    {at + 1}. {string.Join("\n       ", (memory?["steps"] as JsonArray ?? []).Select(step => $"{step?["prompt"]}: {OneLine(step?["reply"]?.ToString())}"))}"));
        // Known by its subject and topic wherever its memories were judged and named, so one without both was joined on nobody's word.
        if ((output?["memories"] as JsonArray ?? []).Any(memory => memory?["gold"] is JsonObject gold && !GoldMaking.IsPair(gold["subject"]?.ToString() ?? string.Empty, gold["topic"]?.ToString() ?? string.Empty)
            && (memory["steps"] as JsonArray ?? []).Any(step => step?["reply"]?.ToString().Contains("\"memories\"", StringComparison.Ordinal) == true)))
            return (Outcome.Failed, $"200, a Gold of no subject and topic: {told}");
        return each.Any(memory => memory.Steps > 0) && each.All(memory => !memory.Says.StartsWith(GoldMaking.FailedPrefix, StringComparison.Ordinal)) ? (Outcome.Answered, told) : (Outcome.Failed, $"200, without a memory looked back from: {told}");
    }

    // How many Silver memories a learning run says it wrote, and 0 when it says none, since what to keep is a model's choice.
    public static int SilverWritten(string learned)
        => System.Text.RegularExpressions.Regex.Match(learned, @"(\d+) Silver written") is { Success: true } said ? int.Parse(said.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;

    // A memory that names no turn or no Bronze of its turns fails the try.
    public static (Outcome Outcome, string Detail) JudgeSilver(IReadOnlyList<KustoRow> rows)
        => (rows.All(row => row.Strings("TranscriptIds").Count > 0 && row.Strings("BronzeKeys") is { Count: > 0 } keys && keys.All(key => row.Strings("TranscriptIds").Any(turn => key.StartsWith(turn + "|", StringComparison.Ordinal)))) ? Outcome.Answered : Outcome.Failed,
            $"{rows.Count} Silver made: {string.Join(" / ", rows.Select(row => $"{row.Text("Chunk")} [{row.Strings("BronzeKeys").Count} Bronze, {row.Strings("TranscriptIds").Count} turns]"))}");

    // What the third saying's chunker would be shown of the second, handed in as it is before either lands, so the query is run by a real cluster
    // at the padding a new eve starts with.
    public static string CallPaddingQuery(IReadOnlyList<DateTimeOffset> times)
        => ChunkPadding.BronzeQuery(UserId, "no such conversation", "none", times[^1],
            [new ChunkRechunking.PriorTurn(CallSayings[^2].Prompt, CallSayings[^2].Response, times[^2].UtcDateTime)]);

    // The Silver a call of two chunks would be shown, run by a real cluster too, since a live call goes on without it when it cannot be read.
    public static string KnownSilverQuery(DateTimeOffset now)
        => KnownSilver.Query(UserId, Enumerable.Range(1, 2).Select(position => new ChunkRechunking.Bronze("none", TranscriptLanes.UserSummaryAuthor, position, ChunkKinds.Fact, TrueSayings[^1], now.UtcDateTime, [])).ToList());

    // Null while sayings are still to land; otherwise whether each reads back once, in order, with its own answer and time. The call is stamped back in time, so what
    // another check told within its minute stands among its rows and is passed over.
    public static (Outcome Outcome, string Detail)? JudgeCallRead(IReadOnlyList<KustoRow> read, IReadOnlyList<DateTimeOffset> times)
    {
        var rows = read.Where(row => CallSayings.Any(saying => saying.Prompt == row.Text("Prompt"))).ToList();
        if (rows.Count < CallSayings.Count)
            return null;
        bool same = rows.Count == CallSayings.Count && rows.Select((row, index) => row.Time("Timestamp") == times[index]
            && row.Text("Prompt") == CallSayings[index].Prompt && row.Text("Response") == CallSayings[index].Response).All(right => right);
        return same
            ? (Outcome.Answered, $"a call of {CallSayings.Count} sayings kept in order, each with its answer and time")
            : (Outcome.Failed, "a call read back as " + OneLine(string.Join(" / ", rows.Select(row => $"{row.Text("Timestamp")} {row.Text("Prompt")} {row.Text("Response")}"))));
    }

    // Four turns of an invented person with what a chunker made of them: three chunks true to their turns, of the sorts once set aside by mistake, a quiz question,
    // an option and a plain fact, and one that took "them" for the dogs. decision-a-try-has-the-copy-judge-chunks-with-known-answers
    public const string MisreadSaying = "The person wants to get rid of their two dogs.";

    public static readonly IReadOnlyList<string> TrueSayings =
    [
        "eve asked whether a lighthouse lamp is kept dark at night, true or false.",
        "eve offered blue, green or white as a colour for the boat.",
        "The person's boat is named Marigold."
    ];

    // Two facts already known: the boat's name in other words, which the call should join, and an offer of other colours, which it never may.
    public const string KnownAlready = "The boat is called Marigold.";
    public const string KnownOtherwise = "eve offered red, black or gold as a colour for the boat.";

    public static Call Sayings()
        => new(ChunkRechunking.FunctionName, new JsonObject
        {
            ["userId"] = UserId,
            [ChunkRechunking.SayingsField] = new JsonArray(
                Saying("Quiz me on harbors.", "True or false: a lighthouse lamp is kept dark at night.", TranscriptLanes.EveSummaryAuthor, ChunkKinds.Question, TrueSayings[0]),
                Saying("What colour should I paint my boat?", "You could paint it blue, green or white.", TranscriptLanes.EveSummaryAuthor, ChunkKinds.Fact, TrueSayings[1]),
                Saying("My boat is named Marigold. Its sails are torn. My two dogs sleep on the deck.", "Torn sails will not hold the wind.", TranscriptLanes.UserSummaryAuthor, ChunkKinds.Fact, TrueSayings[2]),
                Saying("Get rid of them.", "Done, the torn sails are thrown out, and your dogs keep the deck.", TranscriptLanes.UserSummaryAuthor, ChunkKinds.Plan, MisreadSaying)),
            [ChunkRechunking.KnownField] = new JsonArray(
                new JsonObject { ["author"] = TranscriptLanes.UserSummaryAuthor, ["subject"] = "boat", ["fact"] = KnownAlready },
                new JsonObject { ["author"] = TranscriptLanes.EveSummaryAuthor, ["subject"] = "boat", ["fact"] = KnownOtherwise })
        });

    private static JsonNode Saying(string prompt, string response, string author, string kind, string chunk)
        => new JsonObject { ["prompt"] = prompt, ["response"] = response, ["chunks"] = new JsonArray(new JsonObject { ["author"] = author, ["kind"] = kind, ["chunk"] = chunk }) };

    // The copy's judgment of the sayings against their right answers: no true one called misread, the misread one caught, and nothing joined to a
    // known fact it does not repeat. A repeat left unjoined is said and not failed, since it costs a second row and never a wrong one.
    public static (Outcome Outcome, string Detail) JudgeSayings(int status, string body)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;

        if (JsonNode.Parse(body)?["output"] is not JsonObject output || output["quarantined"] is not JsonArray quarantined)
            return (Outcome.Failed, $"200, without judging: {OneLine(JsonNode.Parse(body)?["output"]?.ToString())}");

        var misread = quarantined.Where(row => row?["reason"]?.ToString() == ChunkRechunking.Misread).Select(row => row!["chunk"]?.ToString() ?? string.Empty).ToList();
        if (TrueSayings.FirstOrDefault(misread.Contains) is { } wronged)
            return (Outcome.Failed, $"200, a true memory called misread: {wronged}");
        var facts = (output["silver"] as JsonArray ?? []).Select(row => row?["chunk"]?.ToString() ?? string.Empty).ToList();
        if (facts.Contains(KnownOtherwise))
            return (Outcome.Failed, $"200, a memory joined to one it does not repeat: {KnownOtherwise}");
        return misread.Contains(MisreadSaying)
            ? (Outcome.Answered, $"{TrueSayings.Count} true memories kept, the misread one caught and the one said again {(facts.Contains(KnownAlready) ? "joined" : "left on its own")}")
            : (Outcome.Failed, $"200, a misread memory not caught: {MisreadSaying}");
    }

    // Trip has a capital because the copy holds no lexicons, where only a name is taken as a word.
    // One step of the prompts tried on made-up words, as the Prompts page asks for it, every reply so far handed back.
    public static Call TryPrompts(DateTimeOffset saidAt, string replies)
        => new(PromptTrial.FunctionName, new JsonObject
        {
            ["userId"] = UserId, [PromptTrial.SaidField] = "Yesterday I sold my boat Marigold to my neighbor because the sails were torn. By the way, our Trip to New Mexico is on Friday.",
            [PromptTrial.SaidAtField] = saidAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture), [PromptTrial.UnsavedField] = "{}", [PromptTrial.RepliesField] = replies,
        });

    // More asks than a try's steps, so one that never ends fails.
    public const int MostTrySteps = 30;

    // Null while steps are left, with the replies to hand back; what a real model makes of the words is its own, but every tier must have been asked and answered,
    // and the trip must stand apart from the city it goes to, which a real model once made one thing of.
    public static ((Outcome Outcome, string Detail)? Verdict, string Replies) JudgeTryPrompts(int status, string body)
    {
        var verdict = Judge(status, body);
        if (verdict.Outcome != Outcome.Answered)
            return (verdict, "[]");
        if (JsonNode.Parse(body)?["output"] is not JsonObject output || output["calls"] is not JsonArray calls)
            return ((Outcome.Failed, $"200, without trying: {OneLine(JsonNode.Parse(body)?["output"]?.ToString())}"), "[]");
        if (output["done"]?.GetValue<bool>() != true)
            return (null, calls.ToJsonString());
        var asked = calls.OfType<JsonObject>().ToList();
        string told = $"{asked.Count} calls, {OneLine(output["message"]?.ToString())} {string.Join(" / ", (output["silver"] as JsonArray ?? []).Select(silver => silver?["memory"]?.ToString()))}".Trim();
        var nodes = (output["graph"]?["nodes"] as JsonArray ?? []).Select(node => (node?["forms"] as JsonArray ?? []).Select(form => form?.ToString() ?? string.Empty).ToList()).ToList();
        told += $", nodes {string.Join(" / ", nodes.Select(forms => string.Join(" + ", forms)))}, left out {string.Join(", ", (output["graph"]?["wrong"] as JsonArray ?? []).Select(word => $"{word?["word"]} {word?["why"]}"))}"
            + $", not read {(output["graph"]?["unread"] as JsonArray)?.Count ?? 0}";
        if (!nodes.Any(forms => forms is ["trip"]))
            return ((Outcome.Failed, $"{told}: the trip is not a thing of its own"), "[]");
        bool ran = asked.Any(call => call["prompt"]?.ToString() == NodeMaking.GroupWords.Name) && asked.Select(call => call["prompt"]?.ToString()).Distinct().Count() > NodeMaking.SilverPrompts.Count + 1 && asked[^1]["error"]?.ToString() == string.Empty;
        return ((ran ? Outcome.Answered : Outcome.Failed, told), "[]");
    }

    public enum Outcome { Answered, NotGranted, Failed }

    // What a try came to, as the page's In Flight reads it back; nothing for a run stopped before its rows settled, which tried nothing.
    // decision-the-test-copys-last-try-is-a-line-in-logs
    public static string? TryLine(string prefix, string? rows, bool up, int notAnswering, string? change)
        => rows is not ("success" or "failure")
            ? null
            : $"Try of {prefix}: {(up ? "up" : "not answering")}, {(rows == "success" && notAnswering == 0 ? "passed" : "failed")}, "
                + (string.IsNullOrWhiteSpace(change) ? "a change with no name yet" : OneLine(change));

    // 401 and 403 are the invoke role not yet granted to the deploy identity on test, a person row, so they wait on him rather than fail the deploy;
    // anything else short of a Succeeded envelope is the change not working.
    public static (Outcome Outcome, string Detail) Judge(int status, string body)
    {
        if (status is 401 or 403)
            return (Outcome.NotGranted, $"{status}, the deploy identity does not hold the invoke role on test yet");

        if (status != 200)
            return (Outcome.Failed, $"{(status == 0 ? "no answer" : status.ToString())}: {OneLine(body)}");

        string? said = null;
        try
        {
            said = JsonNode.Parse(body)?["status"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
        }

        if (said != "Succeeded")
            return (Outcome.Failed, $"200 with status {said ?? "unreadable"}: {OneLine(body)}");

        return MemoryFailure(body) is { } failure
            ? (Outcome.Failed, $"200, without memory: {failure}")
            : (Outcome.Answered, "200, Succeeded");
    }

    // How enrich_prompt says, under its answer's last rule, that it answered without memory; it still says Succeeded, so a chat gets the instructions.
    private static readonly string[] WithoutMemory = ["recall failed", "memories not read", "instructions not read", "vector not made", "failed"];

    private static string? MemoryFailure(string body)
    {
        if (JsonNode.Parse(body)?["output"] is not JsonValue value || !value.TryGetValue(out string? output))
            return null;

        int rule = output.LastIndexOf($"\n{PackedPromptReport.SectionRule}\n", StringComparison.Ordinal);
        return rule < 0
            ? null
            : output[rule..].Split('\n').FirstOrDefault(line => WithoutMemory.Any(label => line.StartsWith($"{label}: ", StringComparison.Ordinal))) is { } line ? OneLine(line) : null;
    }

    // One run of the ask pipeline, read as the call it made; a run that failed carries the function's own error.
    public static (Outcome Outcome, string Detail) JudgeRun(string? status, string message, IReadOnlyList<DataFactoryActivityRun> activities)
        => JudgeCall(status, message, activities, DataFactoryPipelinePublication.AskActivity).Verdict;

    // One run of the errors pipeline, read as its first call of triage_errors, whose own line in Logs is then looked for.
    public static (Outcome Outcome, string Detail) JudgeTriage(string? status, string message, IReadOnlyList<DataFactoryActivityRun> activities)
        => JudgeCall(status, message, activities, DataFactoryPipelinePublication.TriageErrorsActivity).Verdict;

    // Counts the lines a function wrote since a moment, or those of any that hold the words given. decision-a-job-that-leaves-no-line-counts-as-an-error
    public static string LineQuery(string function, DateTimeOffset since, string? holding = null)
        => $"{EveTables.Logs} | where Timestamp > {KustoText.Time(since)} and Message contains {KustoText.Quote(holding ?? QuietJobs.AnsweredLine(function))} | count";

    // What refine_chunks runs, by file.
    private static readonly string[] LearningFiles = ["ChunkRefining.cs", "SilverMaking.cs", "SilverTools.cs", "PromptTable.cs", "BronzeSteps.cs", "SilverFunctions.cs", "PromptTools.cs", "ChunkRechunking.cs", "ChunkDistilling.cs", "MemoryVectors.cs", "OperationalTools.cs", "JobServer.cs"];

    // Whether this try makes the copy learn: always while learning is not paused, else only for a change to what learns, or one whose files are not known.
    public static bool Learns(string? changedFiles, bool paused)
        => !paused || string.IsNullOrWhiteSpace(changedFiles)
            || Touches(changedFiles, LearningFiles);

    // One run of the medallion pipeline: refine_chunks says Succeeded whatever became of each person's Silver and Gold, so what it says of each is read.
    public static (Outcome Outcome, string Detail) JudgeLearning(string? status, string message, IReadOnlyList<DataFactoryActivityRun> activities)
    {
        var (verdict, output) = JudgeCall(status, message, activities, DataFactoryPipelinePublication.RefineActivity);
        if (verdict.Outcome != Outcome.Answered)
            return verdict;

        var refined = JsonNode.Parse(output!)?["output"] as JsonObject;
        var said = (refined?["people"] as JsonArray ?? []).SelectMany(person =>
            (person?["distilled"] as JsonArray ?? []).Select(subject => subject?["message"]).Prepend(person?["silver"])).Append(refined?["message"]);
        // Words from the code mean the Prompts table was not read.
        if (said.Select(line => line?.ToString() ?? string.Empty).FirstOrDefault(line => FailedToLearn.Any(line.StartsWith) || line.Contains(PromptTable.FromTheCode, StringComparison.Ordinal)) is { } failure)
            return (Outcome.Failed, $"200, without learning: {OneLine(failure)}");

        // A run that met nothing to read ran none of the code that learns, so it proves nothing.
        long read = (refined?["people"] as JsonArray ?? []).Sum(person => person?["turnsRead"] is JsonValue value && value.TryGetValue(out long turns) ? turns : 0);
        return read == 0
            ? (Outcome.Failed, $"200, with nothing to learn from: {OneLine(refined?["message"]?.ToString())}")
            : (Outcome.Answered, OneLine(refined?["message"]?.ToString() is { Length: > 0 } summary ? summary : verdict.Detail));
    }

    // How a making of Silver and distill_chunks begin the message of a model call that failed or could not be read, and refine_chunks one it skipped.
    private static readonly string[] FailedToLearn = [SilverMaking.FailedPrefix, "Distilling failed", ChunkRefining.SkippedPrefix];

    private static ((Outcome Outcome, string Detail) Verdict, string? Output) JudgeCall(string? status, string message, IReadOnlyList<DataFactoryActivityRun> activities, string activityName)
    {
        if (status is null)
            return ((Outcome.Failed, "nothing in the time allowed"), null);
        if (status != "Succeeded")
            return ((Outcome.Failed, $"{status}: {OneLine(message)}"), null);

        return activities.FirstOrDefault(activity => activity.Name == activityName)?.Output is { } output
            ? McpAnswer.Text(output) is { } answered ? (Judge(200, answered), answered) : (Judge(200, output), output)
            : ((Outcome.Failed, "a run whose answer could not be read"), null);
    }

    private static string OneLine(string? text)
    {
        string line = (text ?? string.Empty).ReplaceLineEndings(" ").Trim();
        return line.Length <= 300 ? line : line[..300];
    }
}
