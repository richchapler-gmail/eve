using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// Where what a chat asked for waits for a person's press: one record an ask, by id.
public interface IWaitingAskStore
{
    Task WriteAsync(string id, string ask, CancellationToken cancellationToken);

    Task<IReadOnlyList<(string Id, string Ask)>> ListAsync(CancellationToken cancellationToken);

    // The ask and its removal in one, so one press runs it once however often it is pressed; null when it is gone.
    Task<string?> TakeAsync(string id, CancellationToken cancellationToken);
}

// The few actions a chat may ask for and only a press on eve's own web page starts, since every chat and developer is signed in as the person.
// decision-four-actions-start-only-from-a-press-on-the-web-page
public sealed class OwnerPress
{
    public const string ListFunctionName = "get_waiting_asks";
    public const string AnswerFunctionName = "answer_waiting_ask";
    public const string ContainerName = "waiting-asks";

    // The header the gateway sets on every call, over anything the caller sent, to where its signed token says the sign-in began.
    public const string SignedInFromHeader = "Eve-Signed-In-From";
    public const string SignedInFromClaim = "signed_in_from";
    public const string FromPage = "page";
    public const string FromChat = "chat";

    public const string IdField = "id";
    public const string YesField = "yes";
    public const string WaitingField = "waitingForPress";
    public const string UserIdField = "userId";

    // An ask left a day is dropped, so a press never starts something long forgotten; the count and length bound what a chat gone wrong can pile up.
    public static readonly TimeSpan AskLife = TimeSpan.FromDays(1);
    public const int MostWaiting = 10;
    public const int LongestAsk = 20_000;

    // Hearth's command tool, once there is one, is a line here and starts only from a press too.
    public static IReadOnlyList<string> Actions { get; } = [HearthWork.StartFunctionName, ConfigureAnswer.SetInstructionFunctionName, PromptTable.SetFunctionName, maas.Purge.PurgeRecordedData.ToolName, AddUser.FunctionName];

    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly IWaitingAskStore _store;
    private readonly Func<DateTimeOffset> _now;
    private readonly IReadOnlyDictionary<string, Func<JsonObject, CancellationToken, Task<JsonNode?>>> _work;
    private readonly Action<string>? _log;
    private readonly Func<JsonObject, CancellationToken, Task<JsonNode?>>? _questions;
    private readonly Func<JsonObject, CancellationToken, Task<JsonNode?>>? _answerQuestion;

    public OwnerPress(IWaitingAskStore store, Func<DateTimeOffset> now, IReadOnlyDictionary<string, Func<JsonObject, CancellationToken, Task<JsonNode?>>> work, Action<string>? log = null,
        Func<JsonObject, CancellationToken, Task<JsonNode?>>? questions = null, Func<JsonObject, CancellationToken, Task<JsonNode?>>? answerQuestion = null)
    {
        _questions = questions;
        _answerQuestion = answerQuestion;
        _store = store;
        _now = now;
        _work = work;
        _log = log;
    }

    public Func<JsonObject, CancellationToken, Task<JsonNode?>> WorkOf(string action)
        => _work.TryGetValue(action, out var work) ? work : throw new ArgumentException($"{action} is not one of the actions a press starts.");

    // What a chat gets in place of the action: the ask kept, and the words that say who can start it. The same ask twice waits once, and one about a thing already
    // asked about takes the older one's place under an id of its own, so a press meant for the older starts nothing. about names the thing where the input's own words may not.
    public async Task<JsonNode?> AskAsync(string action, JsonObject body, CancellationToken cancellationToken, string? about = null)
    {
        _ = WorkOf(action);
        string user = TextOf(body, UserIdField) ?? throw new ArgumentException("An ask names the person whose press it waits for.");
        about ??= AboutOf(action, body);

        var waiting = await WaitingForAsync(user, cancellationToken).ConfigureAwait(false);
        var (input, joined, apart) = ((JsonObject)body.DeepClone(), new List<Ask>(), new List<Ask>());
        // Newest first, so what a newer one settled is not undone by an older.
        foreach (var older in waiting.Where(ask => ask.Action == action && about is not null && ask.About == about).Reverse())
        {
            var both = action == PromptTable.SetFunctionName ? PromptTable.JoinAsks(older.Input, input) : input;
            (both is null ? apart : joined).Add(older);
            input = both ?? input;
        }
        if (input.ToJsonString(Readable).Length > LongestAsk)
            throw new ArgumentException($"Nothing was done: an ask holds at most {LongestAsk} characters, so a person can read all of it before pressing.");

        string says = Says(action, input);
        var same = waiting.FirstOrDefault(ask => ask.Action == action && JsonNode.DeepEquals(ask.Input, input));
        if (same is null)
        {
            var left = waiting.Except(joined).ToList();
            if (left.Count >= MostWaiting)
                throw new InvalidOperationException($"Nothing was done: {MostWaiting} asks already wait for a press on eve's web page, and no more are kept until some are answered. They are: {string.Join("; ", left.Select(ask => Short(Says(ask.Action, ask.Input))))}.");
            string id = Guid.NewGuid().ToString("N");
            var ask = new JsonObject { [IdField] = id, ["action"] = action, ["askedAt"] = _now().ToString("O"), [AboutField] = about, ["input"] = input.DeepClone() };
            await _store.WriteAsync(id, ask.ToJsonString(Readable), cancellationToken).ConfigureAwait(false);
            _log?.Invoke($"{action} asked for by {user}'s chat, waiting for a press on the web page");
        }
        // Kept first and cleared after, so nothing asked for is lost between the two.
        joined.RemoveAll(ask => ask == same);
        foreach (var older in joined)
            if (await _store.TakeAsync(older.Id, cancellationToken).ConfigureAwait(false) is not null)
                _log?.Invoke($"{action} asked for by {user}'s chat at {older.AskedAt:O} no longer waits: a newer ask about the same thing took its place");

        var answer = new JsonObject
        {
            [WaitingField] = true,
            ["done"] = false,
            ["ask"] = says,
            ["message"] = "Not done yet. A chat can ask for this and only the person can start it: it waits on the Dashboard of eve's web page, under Pending Approval, for one day. Tell them so, and do not try another way.",
        };
        if (joined.Count > 0)
            answer[TookPlaceField] = new JsonArray(joined.Select(ask => (JsonNode?)Says(ask.Action, ask.Input)).ToArray());
        if (apart.Count > 0)
            answer[StillWaitsField] = $"An older ask about the same thing still waits beside this one: {string.Join("; ", apart.Select(ask => Short(Says(ask.Action, ask.Input))))}. It asks for something this one leaves out, and was made on another version, or one of the two adds the prompt and the other changes it. To make them one, ask again with everything both ask for.";
        return answer;
    }

    public const string TookPlaceField = "tookThePlaceOf";
    public const string StillWaitsField = "stillWaits";
    private const string AboutField = "about";

    // The one thing an ask is about, or null where each stands alone: an instruction not yet made, or an erasing, which is only ever the same as one word for word like it.
    private static string? AboutOf(string action, JsonObject input) => action switch
    {
        HearthWork.StartFunctionName => action,
        ConfigureAnswer.SetInstructionFunctionName => TextOf(input, IdField)?.Trim(),
        PromptTable.SetFunctionName => TextOf(input, PromptTable.NameField) is { } name ? PromptTable.IdOf(name) : null,
        AddUser.FunctionName => AddUser.AccountName(TextOf(input, AddUser.NameField)),
        _ => null,
    };

    private static string Short(string says) => says.Length <= 100 ? says : $"{says[..97]}...";

    // An ask overtaken, the same thing having been done since on the person's own words, no longer waits; the fields say what makes two the same.
    public async Task DropAsync(string action, JsonObject body, IReadOnlyList<string> fields, CancellationToken cancellationToken)
    {
        if (TextOf(body, UserIdField) is not { } user)
            return;
        foreach (var ask in await WaitingForAsync(user, cancellationToken).ConfigureAwait(false))
            if (ask.Action == action && fields.All(field => TextOf(ask.Input, field) == TextOf(body, field)) && (action != PromptTable.SetFunctionName || PromptTable.Holds(body, ask.Input)))
                await _store.TakeAsync(ask.Id, cancellationToken).ConfigureAwait(false);
    }

    // MCP tool: get_waiting_asks, what waits for the asking person's press, oldest first, in words and exactly as it would run.
    public async Task<JsonNode?> ListAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var waiting = TextOf(body, UserIdField) is { } user ? await WaitingForAsync(user, cancellationToken).ConfigureAwait(false) : [];
        var questions = (await QuestionsAsync(body, cancellationToken).ConfigureAwait(false)).Select(question => (JsonNode?)new JsonObject
        {
            [IdField] = question.Id, ["action"] = QuestionAction, ["says"] = question.Says, ["undone"] = !ApproveAllRules.IsCareful($"{question.Says}\n{question.Words}"),
            ["inApproveAll"] = ApproveAllRules.IsInApproveAll(question.Says, question.Words),
            ["askedAt"] = question.SavedAt, ["input"] = new JsonObject { ["words"] = question.Words },
        });
        var asks = new JsonArray(waiting.Select(ask => (JsonNode?)new JsonObject
            {
                [IdField] = ask.Id, ["action"] = ask.Action, ["says"] = Says(ask.Action, ask.Input), ["undone"] = CanBeUndone(ask.Action),
                ["inApproveAll"] = ApproveAllRules.IsInApproveAll(ask.Action, CanBeUndone(ask.Action)),
                ["askedAt"] = ask.AskedAt.ToString("O"), ["input"] = WithoutUser(ask.Input),
            }).Concat(questions).ToArray());
        var button = ApprovalList.ApproveAll(asks.Count(ask => ask!["inApproveAll"]!.GetValue<bool>()), asks.Count);
        return new JsonObject
        {
            ["asks"] = asks,
            ["approveAll"] = button is null ? null : new JsonObject { ["words"] = button.Words, ["why"] = button.Why, ["enabled"] = button.Enabled },
        };
    }

    // MCP tool, from the web page alone: answer_waiting_ask, yes runs the ask exactly as it was kept, no drops it.
    public async Task<JsonNode?> AnswerAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? user = TextOf(body, UserIdField), id = TextOf(body, IdField);
        if (body[YesField] is not JsonValue answer || !answer.TryGetValue(out bool yes))
            throw new ArgumentException($"{YesField} is true to start it or false to drop it.");
        if (id?.StartsWith("q-", StringComparison.Ordinal) == true)
            return await AnswerQuestionAsync(body, id, yes, cancellationToken).ConfigureAwait(false);
        if (user is null || (await WaitingForAsync(user, cancellationToken).ConfigureAwait(false)).FirstOrDefault(each => each.Id == id) is not { } ask
            || await _store.TakeAsync(ask.Id, cancellationToken).ConfigureAwait(false) is null)
            return new JsonObject { ["done"] = false, ["message"] = "That is no longer waiting: it was answered already, a newer ask took its place, or a day passed." };

        // A prompt says who wrote each version, and the press alone would name the person who allowed it.
        if (ask.Action == PromptTable.SetFunctionName)
            ask.Input[PromptTable.AskedInChatField] = true;
        _log?.Invoke($"{ask.Action} {(yes ? "started" : "turned down")} by {user}'s press on the web page");
        return yes
            ? new JsonObject { ["done"] = true, ["answer"] = (await WorkOf(ask.Action)(ask.Input, cancellationToken).ConfigureAwait(false))?.DeepClone() }
            : new JsonObject { ["done"] = false, ["dropped"] = true, ["message"] = "Dropped, and nothing was changed." };
    }

    // The yes-or-no questions on the queue, the same ones the panel by the clock lists, so everything that waits for a yes is in one box. Each is named
    // with when its words were last set, so a press is held to the words on the screen. Its answer is written on the question and starts nothing.
    public const string QuestionAction = "question";
    private sealed record Question(string Id, string ItemId, string SavedAt, string Says, string Words);

    private async Task<IReadOnlyList<Question>> QuestionsAsync(JsonObject body, CancellationToken cancellationToken)
        => _questions is null ? [] : ((await _questions(body, cancellationToken).ConfigureAwait(false))?["questions"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(each => new Question($"{TextOf(each, "itemId")}@{TextOf(each, "savedAt")}", TextOf(each, "itemId") ?? "", TextOf(each, "savedAt") ?? "", TextOf(each, "question") ?? "", TextOf(each, "words") ?? "")).ToList();

    private async Task<JsonNode?> AnswerQuestionAsync(JsonObject body, string id, bool yes, CancellationToken cancellationToken)
    {
        if (_answerQuestion is null || (await QuestionsAsync(body, cancellationToken).ConfigureAwait(false)).FirstOrDefault(each => each.Id == id) is not { } question)
            return new JsonObject { ["done"] = false, ["message"] = "That question changed or was answered since you read it. Look again, then press." };
        var answer = (JsonObject)body.DeepClone();
        (answer["itemId"], answer["readAt"], answer["question"], answer["words"], answer["answer"]) = (question.ItemId, question.SavedAt, question.Says, question.Words, yes ? "Yes" : "No");
        var saved = await _answerQuestion(answer, cancellationToken).ConfigureAwait(false);
        bool kept = saved?["saved"] is JsonValue flag && flag.TryGetValue(out bool given) && given;
        return new JsonObject { ["done"] = kept, ["message"] = kept ? $"{(yes ? "Yes" : "No")}, written down: {question.Says}" : saved?["message"]?.ToString() ?? "Not saved." };
    }

    // An erasing cannot be taken back; the others can, by Stop, by the instruction's or the prompt's earlier version or by taking the person out.
    public static bool CanBeUndone(string action) => action != maas.Purge.PurgeRecordedData.ToolName;

    // The ask in plain words, made here from what would run, so a chat's own telling of it never reaches the page.
    public static string Says(string action, JsonObject input)
    {
        string? id = TextOf(input, IdField), text = TextOf(input, "text"), whom = TextOf(input, "for");
        bool retired = input["retired"] is JsonValue flag && flag.TryGetValue(out bool given) && given;
        return action switch
        {
            HearthWork.StartFunctionName => "Let Hearth work for eve again",
            maas.Purge.PurgeRecordedData.ToolName => maas.Purge.PurgeRecordedData.GroupNamed(TextOf(input, "kind")) is { } group ? SaysErase(group) : "Erase a kind of record eve does not have",
            ConfigureAnswer.SetInstructionFunctionName when retired => $"Delete the instruction {id ?? "it does not name"}",
            ConfigureAnswer.SetInstructionFunctionName when id is not null => $"Change the instruction {id}{Whom(whom)}{(text is null ? "" : $" to: {text}")}",
            ConfigureAnswer.SetInstructionFunctionName => $"Add an instruction{Whom(whom)}: {text ?? "with no words"}",
            PromptTable.SetFunctionName when input[PromptTable.VersionField] is JsonValue number && number.TryGetValue(out int version)
                => $"Put back version {version} of the prompt {NameOf(input)}{(Changes(input) is { Length: > 0 } more ? $" and change {more}" : string.Empty)}",
            PromptTable.SetFunctionName when TextOf(input, PromptTable.TierField) is { } tier => $"Add the prompt {NameOf(input)} to {tier}",
            PromptTable.SetFunctionName => $"Change {(Changes(input) is { Length: > 0 } changes ? changes : "nothing")} of the prompt {NameOf(input)}",
            AddUser.FunctionName => SaysAdd(AddUser.AccountName(TextOf(input, AddUser.NameField)), TextOf(input, AddUser.DisplayNameField)),
            _ => action,
        };
    }

    // A prompt's name is a chat's to say, so it stands in quotation marks.
    private static string NameOf(JsonObject input) => TextOf(input, PromptTable.NameField) is { } name ? $"\"{name}\"" : "with no name";

    private static string Changes(JsonObject input)
        => string.Join(", ", new[] { (PromptTable.NewNameField, $"the name, to \"{TextOf(input, PromptTable.NewNameField)}\""), (PromptTable.WordsField, "the words"), (PromptTable.PositionField, "the place"), (PromptTable.ReadsField, "what is handed to it"), (PromptTable.SizeField, "the size"), (PromptTable.InUseField, "whether it is in use") }
            .Where(each => input[each.Item1] is not null).Select(each => each.Item2));

    // The name shown for them is a chat's to choose, so it stands in quotation marks after what is really given.
    private static string SaysAdd(string? account, string? shownAs)
        => account is null ? "Add a person to eve under a name no account can have"
            : $"Let a new person sign in to eve, as the account {account}{(shownAs is null ? "" : $", shown as \"{shownAs.Trim()}\"")}";

    private static string SaysErase(maas.Purge.PurgeGroup group)
        => maas.Purge.PurgeRecordedData.KeptInBackup(group) is { } kept
            ? $"Erase {group.Label} from memory: {group.Loses}. {kept}"
            : $"Erase {group.Label} for good: {group.Loses}";

    private static string Whom(string? whom) => whom is null ? "" : $" for {(whom == "me" ? "you alone" : whom == "all" ? "everyone" : whom)}";

    private sealed record Ask(string Id, string Action, DateTimeOffset AskedAt, JsonObject Input, string? About);

    // Read by the person who asked alone; an ask past its day, or no longer readable, is cleared on the way.
    private async Task<IReadOnlyList<Ask>> WaitingForAsync(string user, CancellationToken cancellationToken)
    {
        var waiting = new List<Ask>();
        foreach (var (id, text) in await _store.ListAsync(cancellationToken).ConfigureAwait(false))
        {
            var ask = Read(id, text);
            if (ask is null || _now() - ask.AskedAt > AskLife)
                await _store.TakeAsync(id, cancellationToken).ConfigureAwait(false);
            else if (TextOf(ask.Input, UserIdField) == user)
                waiting.Add(ask);
        }
        return waiting.OrderBy(ask => ask.AskedAt).ToList();
    }

    private static Ask? Read(string id, string text)
    {
        try
        {
            return JsonNode.Parse(text) is JsonObject kept && kept["input"] is JsonObject input && TextOf(kept, "action") is { } action && Actions.Contains(action)
                && DateTimeOffset.TryParse(TextOf(kept, "askedAt"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var asked)
                ? new Ask(id, action, asked, (JsonObject)input.DeepClone(), TextOf(kept, AboutField) ?? AboutOf(action, input)) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonObject WithoutUser(JsonObject input)
    {
        var shown = (JsonObject)input.DeepClone();
        shown.Remove(UserIdField);
        return shown;
    }

    private static string? TextOf(JsonObject body, string field)
        => body[field] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}
