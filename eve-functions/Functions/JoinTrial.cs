using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// A trial, gone before this goes live: made-up things asked of Join Names, each list laid out three ways.
public static class JoinTrial
{
    private sealed record Thing(string Word, string Type, string Said);

    private sealed record Lot(string Name, IReadOnlyList<Thing> Known, IReadOnlyList<Thing> Things, IReadOnlyList<string[]> Right);

    private static IEnumerable<Thing> Of(string said, string words, string type = "idea")
        => words.Split(", ").Select(word => word.Split(':')).Select(word => new Thing(word[0], word.Length > 1 ? word[1] : type, said));

    private static IReadOnlyList<Lot> Lots { get; } =
    [
        new("rules", [],
        [
            .. Of("* Stricter sorting: Require both the same label (or a close spelling) and proof that both crates hold the same seed.", "sorting, label, spelling, proof, crates:object, seed:object"),
            .. Of("* Shed limits: Use earlier notes only to find tools, not to bring in new orders or guess owners.", "shed:place, limits, notes, tools:object, orders, owners:person"),
            .. Of("* Basket splitting: Keep apples, pears, and bruised plums separate, even when they came off the same cart.", "basket:object, splitting, apples:object, pears:object, plums:object, cart:object"),
            .. Of("* Steady tagging: Prefer short tags, keep grower names, and pick colors only from the printed chart.", "tagging, tags, growers:person, colors, chart"),
            .. Of("* Clearer bed plans: Describe all nine bed kinds to cut down on mixed planting.", "plans, kinds, planting"),
            .. Of("* Delivery check: Require every crate number exactly once, sorted slips, steady stacking, and plain paper with no extra stamps.", "delivery, check, slips:object, stacking, paper:object, stamps:object"),
        ], []),
        new("lists", [],
        [
            .. Of("Menu board: list the soup, the salad, the special and the price, and nothing else.", "menu, soup, salad, special, price", "object"),
            .. Of("Opening: ovens on, lights on, till counted, floor mopped and the radio low.", "ovens, lights, till, floor, radio", "object"),
            .. Of("For the wedding we need candles, napkins, a cake stand, two ladders and a microphone.", "wedding:event, candles, napkins, cake stand, ladders, microphone", "object"),
            .. Of("Invoices show the date, the vendor, the total and the tax, never the discount.", "invoices:object, date, vendor, total, tax, discount"),
        ], []),
        new("names", [],
        [
            .. Of("My brother Tobias, Toby to everyone, coaches the Riverton Rowing Club.", "tobias:person, toby:person, riverton rowing club:organization"),
            .. Of("The RRC lost its boathouse, its trailer and its flags in the flood.", "rrc:organization, boathouse:place, trailer:object, flags:object, flood:event"),
            .. Of("Pluto, the fat old cat next door, sleeps on the boiler.", "pluto:animal, fat old cat:animal, boiler:object"),
            .. Of("We packed rope, paddles, a whistle and blankets.", "rope, paddles, whistle, blankets", "object"),
            .. Of("Kessler, Doctor Kessler I mean, wants an x-ray and a scan.", "kessler:person, doctor kessler:person, x-ray:object, scan:object"),
        ], [["tobias", "toby"], ["riverton rowing club", "rrc"], ["pluto", "fat old cat"], ["kessler", "doctor kessler"]]),
        new("known", [new("maple street bakery", "place", "I stop at Maple Street Bakery on Fridays."), new("nadia", "person", "Nadia runs the front desk at the clinic."), new("clinic", "place", "Nadia runs the front desk at the clinic."), new("kayak", "object", "The kayak leaks.")],
        [
            .. Of("MSB ran out of rye, seeds, boxes and twine.", "msb:place, rye, seeds, boxes, twine", "object"),
            .. Of("Nadia, the front desk lady, wants a stool, a lamp and a fan.", "Nadia:person, front desk lady:person, stool, lamp, fan", "object"),
            .. Of("House rules: badges, masks, gloves and quiet.", "rules, badges:object, masks:object, gloves:object, quiet"),
        ], [["maple street bakery", "msb"], ["nadia", "Nadia", "front desk lady"]]),
    ];

    private static string Line(int number, Thing thing, string tail) => $"{number.ToString(CultureInfo.InvariantCulture)}. [{thing.Word}] {thing.Type}{tail}\n";

    private static string Block(string tag, IReadOnlyList<Thing> things, int from, string layout, Func<string, string> letter)
    {
        var numbered = things.Select((thing, at) => (Number: from + at + 1, Thing: thing)).ToList();
        return things.Count == 0 ? string.Empty : $"<{tag}>\n" + (layout switch
        {
            "once by letter" => string.Concat(numbered.Select(each => Line(each.Number, each.Thing, $", said in {letter(each.Thing.Said)}"))),
            "under its sentence" => string.Concat(numbered.GroupBy(each => each.Thing.Said).Select(same => same.Count() == 1 ? Line(same.First().Number, same.First().Thing, $": {same.Key}")
                : $"{same.Count()} things said in one breath: {same.Key}\n" + string.Concat(same.Select(each => "  " + Line(each.Number, each.Thing, string.Empty))))),
            _ => string.Concat(numbered.Select(each => Line(each.Number, each.Thing, $": {each.Thing.Said}"))),
        }) + $"</{tag}>\n";
    }

    private static string Given(Lot lot, string layout)
    {
        var said = lot.Known.Concat(lot.Things).Select(thing => thing.Said).Distinct().ToList();
        string letter(string sentence) => ((char)('a' + said.IndexOf(sentence))).ToString();
        string sentences = layout == "once by letter" ? "<sentences>\n" + string.Concat(said.Select(each => $"{letter(each)}. {each}\n")) + "</sentences>\n" : string.Empty;
        return sentences + Block("known", lot.Known, 0, layout, letter) + Block("things", lot.Things, lot.Known.Count, layout, letter);
    }

    private static IEnumerable<string> Pairs(IEnumerable<string> words)
    {
        var all = words.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return all.SelectMany((word, at) => all.Skip(at + 1).Select(other => $"{word}+{other}"));
    }

    public static async Task<JsonNode?> RunAsync(JsonObject body, Func<string, CancellationToken, Task<(string Text, string Error, long In, long Out)>> ask, CancellationToken cancellationToken)
    {
        var (lot, layout) = (Lots.First(each => each.Name == body["lot"]!.ToString()), body["layout"]!.ToString());
        var silver = lot.Things.Select((thing, at) => new NodeTiers.SilverNode("u", $"s{at}", thing.Word, [thing.Word], thing.Type, [], [], [], true, string.Empty, DateTime.UnixEpoch)).ToList();
        var known = lot.Known.Select((thing, at) => new NodeTiers.GoldNode("u", $"g{at}", thing.Word, [thing.Word], thing.Type, [], [], [], [], true, string.Empty, DateTime.UnixEpoch)).ToList();
        string given = Given(lot, layout);
        var right = lot.Right.SelectMany(Pairs).ToHashSet(StringComparer.Ordinal);
        var lines = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            var (text, error, read, wrote) = await ask(given, cancellationToken).ConfigureAwait(false);
            if (NodeMaking.ReadGold(text, silver, known) is not { } reply)
                return $"unread {error} {text.Replace('\n', ' ')[..Math.Min(200, text.Length)]}";
            var joined = reply.Groups.SelectMany(group => Pairs(group.Places.Select(at => silver[at].Words).Concat(group.Known < 0 ? [] : [known[group.Known].Words]))).ToHashSet(StringComparer.Ordinal);
            return $"right {joined.Count(right.Contains)} of {right.Count}, wrong {joined.Count(pair => !right.Contains(pair))}, unsure {reply.Unsure.Count}, problems {reply.Problems.Count}, {read} in {wrote} out"
                + $" | {string.Join(" ; ", joined.Where(pair => !right.Contains(pair)).Take(12))} | missed {string.Join(" ; ", right.Except(joined))} | {string.Join(" ; ", reply.Unsure.Take(4).Select(pair => $"{string.Join("/", pair.Places.Select(at => silver[at].Words))}: {pair.Why}"))}";
        })).ConfigureAwait(false);
        return new JsonObject { ["lines"] = new JsonArray(lines.Select(line => (JsonNode)JsonValue.Create(line)!).ToArray()), ["given"] = given };
    }
}
