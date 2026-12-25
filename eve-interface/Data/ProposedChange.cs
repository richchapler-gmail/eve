using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Data;

// One change to code as the worker writes it: a title, what eve does once it is live, and the words to take out of each file with what stands there instead.
// It is text until GitHub's own workflow puts it on a branch, and what it may touch is decided here, never by the model that wrote it.
// decision-the-worker-proposes-code-and-holds-no-key
public sealed record ProposedChange(string ItemId, string Title, string Said, IReadOnlyList<ProposedEdit> Edits)
{
    // The Activity its Logs row carries, by which GitHub finds it.
    public const string Activity = "proposed-change";
    public const int MostEdits = 20;
    public const int MostCharacters = 40_000;

    private static readonly Regex Titled = new(@"^[A-Z][A-Za-z' ]*: [^ ]+( [^ ]+){0,3}$", RegexOptions.CultureInvariant);
    private static readonly Regex Item = new("^q-[0-9a-f]{4,32}$", RegexOptions.CultureInvariant);
    // Where a worker's change may land: code that runs in eve's own functions and pages, and the tests of it.
    private static readonly Regex Within = new(@"^(eve-functions/Functions|eve-interface/(Data|Diagnostics)|eve-tests)/[A-Za-z0-9_.-]+\.cs$|^eve-interface/Deploy/(WebInterface|SubjectIcons)\.cs$|^eve-interface/Assets/Graph/graph\.js$",
        RegexOptions.CultureInvariant);
    // What decides who may do what, erases, or holds a secret stays a person's to change, wherever it stands, this file with it.
    private static readonly Regex Kept = new(@"(Access|Admin|Auth|Purge|Secret|Credential|SignIn|SignedIn|Password|Token|KeyCache|AskingUser|AgentNames|OwnerPress|ProposedChange|PoolWorker|NextItem|AddUser|ListUsers|HearthWork|WaitingAsk|Approval|ReadyWork)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static bool MayTouch(string path) => Within.IsMatch(path) && !Kept.IsMatch(path[(path.LastIndexOf('/') + 1)..]);

    // The change out of a reply or a kept row, or null when it is none.
    public static ProposedChange? Read(string itemId, JsonNode? said)
    {
        static string Of(JsonNode? from, string name) => from is JsonObject held && held[name] is JsonValue value && value.TryGetValue(out string? text) ? text : "";
        var edits = (said?["edits"] as JsonArray ?? []).OfType<JsonObject>().Select(edit => new ProposedEdit(Of(edit, "path").Trim(), Plain(Of(edit, "find")), Plain(Of(edit, "replace")))).ToList();
        return edits.Count == 0 ? null : new(itemId, Of(said, "title").Trim(), Regex.Replace(Of(said, "said"), @"\s+", " ").Trim(), edits);
    }

    public JsonObject ToJson() => new()
    {
        ["itemId"] = ItemId, ["title"] = Title, ["said"] = Said,
        ["edits"] = new JsonArray(Edits.Select(edit => (JsonNode)new JsonObject { ["path"] = edit.Path, ["find"] = edit.Find, ["replace"] = edit.Replace }).ToArray()),
    };

    // Each file as the change leaves it, or why it cannot be made, in words its writer can mend it by. files holds each file it names as it is live.
    public (IReadOnlyDictionary<string, string> Files, string Refused) Apply(IReadOnlyDictionary<string, string> files)
    {
        var made = new Dictionary<string, string>(StringComparer.Ordinal);
        (IReadOnlyDictionary<string, string>, string) No(string why) => (new Dictionary<string, string>(), why);
        if (!Item.IsMatch(ItemId))
            return No("It names no item.");
        if (!Titled.IsMatch(Title))
            return No("The title is an area, a colon and at most four words, such as \"Memory: Lists Are Whole\".");
        if (Said.Length is 0 or > 600)
            return No("\"said\" is what eve does once this is live, in one to three sentences.");
        if (Edits.Count > MostEdits || Edits.Sum(edit => edit.Find.Length + edit.Replace.Length) > MostCharacters)
            return No(string.Create(CultureInfo.InvariantCulture, $"It is too big: at most {MostEdits} edits and {MostCharacters:N0} characters."));
        for (int number = 1; number <= Edits.Count; number++)
        {
            var edit = Edits[number - 1];
            string which = string.Create(CultureInfo.InvariantCulture, $"Edit {number}, {edit.Path}: ");
            if (!MayTouch(edit.Path))
                return No(which + "this file is not yours to change. If the work needs it, answer \"stuck\" and say so.");
            if (!made.TryGetValue(edit.Path, out string? text) && !files.TryGetValue(edit.Path, out text))
                return No(which + "there is no such file.");
            bool windows = text.Contains("\r\n", StringComparison.Ordinal);
            text = Plain(text);
            int first = edit.Find.Length == 0 ? -1 : text.IndexOf(edit.Find, StringComparison.Ordinal);
            if (first < 0)
                return No(which + "the words in \"find\" are not in the file. Copy them from it exactly, without the line numbers.");
            if (text.IndexOf(edit.Find, first + 1, StringComparison.Ordinal) >= 0)
                return No(which + "the words in \"find\" stand in the file more than once. Take in a line more.");
            if (edit.Find == edit.Replace)
                return No(which + "it changes nothing.");
            text = text[..first] + edit.Replace + text[(first + edit.Find.Length)..];
            made[edit.Path] = windows ? text.Replace("\n", "\r\n", StringComparison.Ordinal) : text;
        }
        return Edits.Any(edit => edit.Path.StartsWith("eve-tests/", StringComparison.Ordinal)) ? (made, "") : No("It has no test. Add one to the file in eve-tests that already covers this.");
    }

    // The last two days' proposals, the newest of each item, for GitHub to open.
    public static string Query => $"{EveTables.Logs} | where Timestamp > ago(2d) and Activity == {KustoText.Quote(Activity)} | summarize arg_max(Timestamp, LogId, Reason) by Message | project LogId, Reason, Timestamp | order by Timestamp asc";

    public LogCapture LogRow(DateTimeOffset now) => new(Guid.NewGuid().ToString("n"), now, LogTypes.Function, Activity, string.Empty, LogLevels.Info, string.Empty, string.Empty,
        $"The worker wrote a change for {ItemId}", ToJson().ToJsonString(), 0, string.Empty, string.Empty, "eve-functions");

    private static string Plain(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}

// The words to take out of a file, exactly as they stand in it and once in the whole of it, and what stands there instead.
public sealed record ProposedEdit(string Path, string Find, string Replace);
