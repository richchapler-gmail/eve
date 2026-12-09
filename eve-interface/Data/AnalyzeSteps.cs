using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace maas.Data;

// One step of dissect, named by what it works out; each row's query is assembled from only the steps it needs: eve-documentation/DECISIONS.md#decision-every-dissect-row-is-its-own-query.
// Dependencies are read off the text with literals stripped, because a hand-kept list beside each line would drift.
public sealed record AnalyzeStep(IReadOnlyList<string> Defines, string Kql)
{
    public static AnalyzeStep Let(string name, string kql) => new([name], kql);

    public static AnalyzeStep Extend(string name, string kql) => new([name], kql);

    public static AnalyzeStep Extends(string[] names, string kql) => new(names, kql);
}

public static class AnalyzeSteps
{
    // The one name every query begins from, and the only one never scanned for: every step descends
    // from the sentence, so counting it as a dependency would say nothing.
    public const string Root = "s";

    // The three the caller supplies. They are not steps - they are substituted as literals when a
    // query is rendered, which is what makes a rendered query runnable as it stands.
    public const string PromptParameter = "prompt";
    public const string SaidAtParameter = "saidAt";
    public const string TimeZoneParameter = "timeZone";

    public static readonly IReadOnlyList<string> Parameters = [PromptParameter, SaidAtParameter, TimeZoneParameter];

    // The lookup tables, declared before anything reads them; a word list that differs by one word is a different Analyze.
    public static readonly IReadOnlyList<AnalyzeStep> Lets =
    [
        AnalyzeStep.Let("stop", """
let stop = dynamic([
"a","an","the","of","to","for","on","in","at","is","are","am","was","were","be","been","being",
"and","or","but","so","if","then","than","as","with","without","about","from","by","into","onto","over","under",
"do","does","did","done","have","has","had","will","would","shall","should","can","could","may","might","must",
"i","me","my","mine","myself","we","us","our","ours","you","your","yours",
"he","him","his","she","her","hers","it","its","they","them","their","theirs",
"this","that","these","those","there","here",
"what","where","when","who","whom","whose","why","how","which",
"not","no","nor","very","just","really","s","t","re","ve","ll","d","m",
"up","out","off","again","still","also","too","before","after","ago","now",
"don","doesn","didn","won","isn","aren","wasn","weren","couldn","shouldn","wouldn","haven","hasn","hadn","ain",
"because","since","though","although","maybe","honestly","actually","anyway","rather","instead","well",
"please","thanks","thank","hey","hi","hello","ok","okay","yeah","yep","nope","let","lets","going","gonna"
]);
"""),
        AnalyzeStep.Let("weekdays", """let weekdays = dynamic(["sunday","monday","tuesday","wednesday","thursday","friday","saturday"]);"""),
        AnalyzeStep.Let("weekabbr", """let weekabbr = dynamic(["Sun","Mon","Tue","Wed","Thu","Fri","Sat"]);"""),
        AnalyzeStep.Let("months", """let months = dynamic(["january","february","march","april","may","june","july","august","september","october","november","december"]);"""),
        AnalyzeStep.Let("timewords", """let timewords = dynamic(["today","tonight","tomorrow","yesterday","morning","afternoon","evening","night","noon","midnight","now","later","soon","ago","next","last","week","month","year","weekend","day","days","weeks","months","years","sunday","monday","tuesday","wednesday","thursday","friday","saturday","january","february","march","april","may","june","july","august","september","october","november","december"]);"""),
        AnalyzeStep.Let("numwords", """let numwords = dynamic({"a":1,"an":1,"one":1,"two":2,"three":3,"four":4,"five":5,"six":6,"seven":7,"eight":8,"nine":9,"ten":10,"eleven":11,"twelve":12,"couple":2,"few":3});"""),
        AnalyzeStep.Let("firstperson", """let firstperson = dynamic(["i","me","my","mine","myself","we","us","our","ours"]);"""),
        AnalyzeStep.Let("commoncaps", """let commoncaps = dynamic(["i","im","ive","id","the","a","an","what","whats","where","when","who","why","how","which","hey","hi","hello","my","this","that","it","is","are","do","did","can","could","please","good","thanks","yes","no","there","we","they","she","he","let","lets","and","but","so","if","every","some","any","also","then","now","well","ok","okay","oh","actually","anyway","maybe","her","his","their","our","your","you","nothing","call","remind","book","find","show","tell","set","add","send","play","cancel","move","start","stop","get","take","put","check","email","text","dinner","lunch"]);"""),
        AnalyzeStep.Let("verbhints", """let verbhints = dynamic(["go","goes","went","gone","come","came","see","saw","get","got","take","took","make","made","find","found","give","gave","tell","told","know","knew","think","thought","want","like","love","hate","need","book","file","grab","invite","meet","buy","bought","pay","paid","send","sent","read","write","wrote","eat","ate","drink","live","work","own","have","play","call","move","drive","drove","run","ran","say","said","do","does","finish","start","cancel","visit","talk","listen","hold","remind","filing","grabbing","listening"]);"""),
        AnalyzeStep.Let("placepreps", """let placepreps = @"\b(?:in|at|to|from|of|near|outside|inside|around|before|after|back to|toward|towards)\s+([A-Z][A-Za-z]*)\b";"""),
        AnalyzeStep.Let("lowerset", """let lowerset = (arr:dynamic) { coalesce(extract_all(@"([a-z0-9]+)", tolower(strcat_array(arr, " "))), dynamic([])) };"""),
        AnalyzeStep.Let("bigrams", """let bigrams = (w0:string) { array_concat(coalesce(extract_all(@"(..)", strcat("^", w0, "$")), dynamic([])), coalesce(extract_all(@"(..)", substring(strcat("^", w0, "$"), 1)), dynamic([]))) };"""),
        AnalyzeStep.Let("knownnames", """let knownnames = dynamic(["james","john","robert","michael","william","david","richard","joseph","thomas","charles","christopher","daniel","matthew","anthony","mark","donald","steven","paul","andrew","joshua","kenneth","kevin","brian","george","edward","ronald","timothy","jason","jeffrey","ryan","jacob","gary","nicholas","eric","jonathan","stephen","larry","justin","scott","brandon","benjamin","samuel","gregory","alexander","patrick","frank","raymond","jack","dennis","jerry","tyler","aaron","jose","adam","nathan","henry","zachary","douglas","peter","kyle","noah","ethan","jeremy","walter","christian","keith","roger","terry","austin","sean","gerald","carl","harold","dylan","arthur","lawrence","jordan","jesse","bryan","billy","bruce","gabriel","logan","alan","juan","albert","willie","elijah","wayne","randy","vincent","mason","roy","ralph","bobby","russell","bradley","philip","eugene","mary","patricia","jennifer","linda","elizabeth","barbara","susan","jessica","sarah","karen","nancy","lisa","margaret","betty","sandra","ashley","dorothy","kimberly","emily","donna","michelle","carol","amanda","melissa","deborah","stephanie","rebecca","laura","sharon","cynthia","kathleen","amy","shirley","angela","helen","anna","brenda","pamela","nicole","samantha","katherine","emma","ruth","christine","catherine","debra","rachel","carolyn","janet","virginia","maria","heather","diane","julie","joyce","victoria","kelly","christina","joan","evelyn","lauren","judith","olivia","frances","martha","cheryl","megan","andrea","hannah","jacqueline","alice","kathryn","gloria","teresa","doris","sara","janice","julia","marie","madison","grace","judy","theresa","beverly","denise","marilyn","amber","danielle","abigail","brittany","diana","natalie","sophia","alexis","lori","kayla","maya","maia","mia","annie","anne","molly","maureen","chloe","ella","lucy","nora","ruby","clara","leo","max","sam","ben","tom","nick","matt","alex","chris","joe","jon","johnny","mike","steve","dave","kate","beth","meg","jen","tony","andy","greg","phil","ray","ted"]);"""),
        AnalyzeStep.Let("strip", """let strip = (w:string) { case(strlen(w) > 4 and w endswith "ies", strcat(substring(w, 0, strlen(w) - 3), "y"), strlen(w) > 4 and w endswith "ing", substring(w, 0, strlen(w) - 3), strlen(w) > 4 and w endswith "ed", substring(w, 0, strlen(w) - 2), strlen(w) > 3 and w endswith "es", substring(w, 0, strlen(w) - 2), strlen(w) > 3 and w endswith "s" and not(w endswith "ss"), substring(w, 0, strlen(w) - 1), w) };"""),
        AnalyzeStep.Let("dedouble", """let dedouble = (w:string) { iff(strlen(w) > 3 and substring(w, strlen(w) - 1, 1) == substring(w, strlen(w) - 2, 1) and array_index_of(dynamic(["s","l","e","o","f"]), substring(w, strlen(w) - 1, 1)) < 0, substring(w, 0, strlen(w) - 1), w) };"""),
        AnalyzeStep.Let("stem", """let stem = (w:string) { dedouble(strip(w)) };"""),
    ];

    // The sentence, read one line at a time in dependency order, so a query that keeps only the steps
    // it needs is still in a runnable sequence.
    public static readonly IReadOnlyList<AnalyzeStep> Pipeline =
    [
        AnalyzeStep.Extend("said_local", """| extend said_local = datetime_utc_to_local(saidAt, timeZone)"""),
        AnalyzeStep.Extend("localday", """| extend localday = startofday(said_local)"""),
        AnalyzeStep.Extend("dow", """| extend dow = tolong(dayofweek(localday) / 1d)"""),
        AnalyzeStep.Extend("low", """| extend low = tolower(s)"""),
        AnalyzeStep.Extend("toks", """| extend toks = coalesce(extract_all(@"([a-z0-9]+)", low), dynamic([]))"""),
        AnalyzeStep.Extend("digits", """| extend digits = coalesce(extract_all(@"\b(\d+)\b", low), dynamic([]))"""),
        AnalyzeStep.Extend("content", """| extend content = set_difference(toks, stop)"""),
        AnalyzeStep.Extend("codes", """| extend codes = coalesce(extract_all(@"\b([A-Za-z]{2,}\d{1,4}[A-Za-z]?)\b", s), dynamic([]))"""),
        AnalyzeStep.Extend("numbered", """| extend numbered = coalesce(extract_all(@"\b((?:assignment|chapter|unit|lesson|room|flight|gate|apartment|apt|suite|version|step|part|phase|level|section|issue|ticket|invoice|order|case|track|page)\s+\d{1,4})\b", low), dynamic([]))"""),
        AnalyzeStep.Extend("capitals", """| extend capitals = coalesce(extract_all(@"\b([A-Z][A-Za-z]*)\b", s), dynamic([]))"""),
        AnalyzeStep.Extend("placecaps", """| extend placecaps = lowerset(coalesce(extract_all(placepreps, s), dynamic([])))"""),
        AnalyzeStep.Extend("_caps", """| extend _caps = iff(array_length(capitals) == 0, dynamic([""]), capitals)"""),
        AnalyzeStep.Extends(["namecaps", "placenames", "peoplenames"], """
| mv-apply c = _caps to typeof(string) on
  (
summarize namecaps = make_set_if(c, isnotempty(c) and array_index_of(commoncaps, tolower(c)) < 0 and array_index_of(weekdays, tolower(c)) < 0 and array_index_of(months, tolower(c)) < 0),
  placenames = make_set_if(c, isnotempty(c) and array_index_of(commoncaps, tolower(c)) < 0 and array_index_of(weekdays, tolower(c)) < 0 and array_index_of(months, tolower(c)) < 0 and array_index_of(placecaps, tolower(c)) >= 0),
  peoplenames = make_set_if(c, isnotempty(c) and array_index_of(commoncaps, tolower(c)) < 0 and array_index_of(weekdays, tolower(c)) < 0 and array_index_of(months, tolower(c)) < 0 and array_index_of(placecaps, tolower(c)) < 0)
  )
"""),
        AnalyzeStep.Extends(["names", "places", "people"], """| extend names = lowerset(namecaps), places = lowerset(placenames), people = lowerset(peoplenames)"""),
        AnalyzeStep.Extend("core", """| extend core = set_difference(set_difference(set_difference(set_difference(set_difference(content, timewords), names), lowerset(numbered)), digits), lowerset(codes))"""),
        AnalyzeStep.Extends(["n_mm", "n_dd"], """| extend n_mm = toint(extract(@"\b(\d{1,2})/(\d{1,2})\b", 1, low)), n_dd = toint(extract(@"\b(\d{1,2})/(\d{1,2})\b", 2, low))"""),
        AnalyzeStep.Extend("n_yy", """| extend n_yy = toint(extract(@"\b\d{1,2}/\d{1,2}/(\d{2,4})\b", 1, low))"""),
        AnalyzeStep.Extend("mname", """| extend mname = extract(strcat(@"\b(", strcat_array(months, "|"), @")\s+(\d{1,2})\b"), 1, low)"""),
        AnalyzeStep.Extend("mday", """| extend mday = toint(extract(strcat(@"\b(", strcat_array(months, "|"), @")\s+(\d{1,2})\b"), 2, low))"""),
        AnalyzeStep.Extends(["fwd_n", "fwd_u"], """
| extend fwd_n = extract(@"\bin\s+(\d+|a|an|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|couple|few)\s+(day|week|month|year)s?\b", 1, low)
| extend fwd_u = extract(@"\bin\s+(\d+|a|an|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|couple|few)\s+(day|week|month|year)s?\b", 2, low)
"""),
        AnalyzeStep.Extends(["ago_n", "ago_u"], """
| extend ago_n = extract(@"\b(\d+|a|an|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|couple|few)\s+(day|week|month|year)s?\s+ago\b", 1, low)
| extend ago_u = extract(@"\b(\d+|a|an|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|couple|few)\s+(day|week|month|year)s?\s+ago\b", 2, low)
"""),
        AnalyzeStep.Extend("fwd_v", """| extend fwd_v = iff(isempty(fwd_n), int(null), coalesce(toint(fwd_n), toint(numwords[fwd_n])))"""),
        AnalyzeStep.Extend("ago_v", """| extend ago_v = iff(isempty(ago_n), int(null), coalesce(toint(ago_n), toint(numwords[ago_n])))"""),
        AnalyzeStep.Extend("dayword", """| extend dayword = extract(strcat(@"\b(?:(next|last|this)\s+)?(", strcat_array(weekdays, "|"), @")\b"), 2, low)"""),
        AnalyzeStep.Extend("daymod", """| extend daymod = extract(strcat(@"\b(?:(next|last|this)\s+)?(", strcat_array(weekdays, "|"), @")\b"), 1, low)"""),
        AnalyzeStep.Extend("daytgt", """| extend daytgt = array_index_of(weekdays, dayword)"""),
        AnalyzeStep.Extend("fwd_days", """| extend fwd_days = iff(daytgt < 0, long(null), iff((daytgt - dow + 7) % 7 == 0, 7, (daytgt - dow + 7) % 7))"""),
        AnalyzeStep.Extend("back_days", """| extend back_days = iff(daytgt < 0, long(null), iff((dow - daytgt + 7) % 7 == 0, 7, (dow - daytgt + 7) % 7))"""),
        AnalyzeStep.Extend("rel", """| extend rel = extract(@"\b(today|tonight|tomorrow|yesterday|this morning|this afternoon|this evening|last night|last week|next week|last month|next month|last year|next year)\b", 1, low)"""),
        AnalyzeStep.Extend("future_markers", """| extend future_markers = coalesce(extract_all(@"\b(will|shall|ll|gonna|tomorrow|tonight|next|soon|later|upcoming)\b", low), dynamic([]))"""),
        AnalyzeStep.Extend("past_state", """| extend past_state = low matches regex @"\b(was|were|had been|had|used to)\b" """.TrimEnd()),
        AnalyzeStep.Extend("past_date_bias", """| extend past_date_bias = past_state and array_length(future_markers) == 0"""),
        AnalyzeStep.Extend("bare0", """
| extend bare0 = case(
isnotnull(n_mm), datetime_add("day", n_dd - 1, datetime_add("month", n_mm - 1, startofyear(said_local))),
isnotempty(mname), datetime_add("day", mday - 1, datetime_add("month", array_index_of(months, mname), startofyear(said_local))),
datetime(null))
"""),
        AnalyzeStep.Extend("bare", """
| extend bare = case(
isnull(bare0), datetime(null),
isnotnull(n_yy), datetime_add("year", iff(n_yy < 100, 2000 + n_yy, n_yy) - getyear(said_local), bare0),
past_date_bias and bare0 > localday, datetime_add("year", -1, bare0),
past_date_bias, bare0,
abs(datetime_add("year", -1, bare0) - localday) < abs(bare0 - localday), datetime_add("year", -1, bare0),
abs(datetime_add("year", 1, bare0) - localday) < abs(bare0 - localday), datetime_add("year", 1, bare0),
bare0)
"""),
        AnalyzeStep.Extend("happens_date", """
| extend happens_date = case(
isnotnull(bare), bare,
isnotnull(fwd_v), case(fwd_u == "day", datetime_add("day", fwd_v, localday), fwd_u == "week", datetime_add("day", 7 * fwd_v, localday), fwd_u == "month", datetime_add("month", fwd_v, localday), datetime_add("year", fwd_v, localday)),
isnotnull(ago_v), case(ago_u == "day", datetime_add("day", -ago_v, localday), ago_u == "week", datetime_add("day", -7 * ago_v, localday), ago_u == "month", datetime_add("month", -ago_v, localday), datetime_add("year", -ago_v, localday)),
daytgt >= 0 and daymod == "last", datetime_add("day", -back_days, localday),
daytgt >= 0 and past_date_bias and daymod != "next", datetime_add("day", -back_days, localday),
daytgt >= 0, datetime_add("day", fwd_days, localday),
rel == "tomorrow", datetime_add("day", 1, localday),
rel == "yesterday" or rel == "last night", datetime_add("day", -1, localday),
rel == "today" or rel == "tonight" or rel == "this morning" or rel == "this afternoon" or rel == "this evening", localday,
rel == "last week", datetime_add("day", -7, localday),
rel == "next week", datetime_add("day", 7, localday),
rel == "last month", datetime_add("month", -1, localday),
rel == "next month", datetime_add("month", 1, localday),
rel == "last year", datetime_add("year", -1, localday),
rel == "next year", datetime_add("year", 1, localday),
datetime(null))
"""),
        AnalyzeStep.Extend("tod", """| extend tod = case(low has "tonight", 20h, low has "this evening", 19h, low has "this morning", 9h, low has "this afternoon", 14h, low has "noon", 12h, 0h)"""),
        AnalyzeStep.Extend("when_happens", """| extend when_happens = iff(isnull(happens_date), datetime(null), happens_date + tod)"""),
        AnalyzeStep.Extend("delta", """| extend delta = iff(isnull(when_happens), long(null), tolong((startofday(when_happens) - localday) / 1d))"""),
        AnalyzeStep.Extend("resolved_dayname", """| extend resolved_dayname = iff(isnull(when_happens), "", tostring(weekdays[tolong(dayofweek(when_happens) / 1d)]))"""),
        AnalyzeStep.Extend("written_slash", """| extend written_slash = extract(@"\b(\d{1,2}/\d{1,2}(?:/\d{2,4})?)\b", 1, low)"""),
        AnalyzeStep.Extend("written_month", """| extend written_month = iff(isempty(mname), "", strcat(mname, " ", tostring(mday)))"""),
        AnalyzeStep.Extend("when_phrase", """| extend when_phrase = strcat_array(set_difference(pack_array(rel, iff(daytgt >= 0, trim(" ", strcat(daymod, " ", dayword)), ""), written_slash, written_month, iff(isnotnull(fwd_v), strcat("in ", fwd_n, " ", fwd_u, "s"), ""), iff(isnotnull(ago_v), strcat(ago_n, " ", ago_u, "s ago"), "")), dynamic([""])), ", ")"""),
        AnalyzeStep.Extend("has_first", """| extend has_first = array_length(set_intersect(toks, firstperson)) > 0"""),
        AnalyzeStep.Extend("time_markers", """| extend time_markers = toint(isnotnull(bare)) + toint(isnotnull(fwd_v)) + toint(isnotnull(ago_v)) + toint(isnotempty(rel)) + toint(daytgt >= 0 and isnull(bare))"""),
        AnalyzeStep.Extend("daymismatch", """| extend daymismatch = daytgt >= 0 and isnotnull(bare) and resolved_dayname != dayword"""),
        AnalyzeStep.Extend("tense_clash", """| extend tense_clash = isnotnull(when_happens) and ((delta > 0 and past_state) or (delta < 0 and array_length(future_markers) > 0))"""),
        AnalyzeStep.Extend("_c3", """| extend _c3 = iff(array_length(core) == 0, dynamic([""]), core)"""),
        AnalyzeStep.Extends(["things", "verbs"], """
| mv-apply w3 = _c3 to typeof(string) on
  (
extend isverb = isnotempty(w3) and (array_index_of(verbhints, w3) >= 0 or array_index_of(verbhints, stem(w3)) >= 0 or w3 endswith "ed" or w3 endswith "ing")
| summarize things = make_list_if(w3, isnotempty(w3) and not(isverb)), verbs = make_list_if(w3, isverb)
  )
"""),
        AnalyzeStep.Extend("picked", """| extend picked = array_slice(array_concat(things, verbs), 0, 3)"""),
        AnalyzeStep.Extend("_tk", """| extend _tk = iff(array_length(toks) == 0, dynamic([""]), toks)"""),
        AnalyzeStep.Extends(["ph3", "ph2"], """
| mv-apply with_itemindex = ix wtk = _tk to typeof(string) on
  (
extend w2x = tostring(toks[ix + 1]), w3x = tostring(toks[ix + 2])
| extend ok2 = array_index_of(core, wtk) >= 0 and array_index_of(core, w2x) >= 0
| extend ok3 = ok2 and array_index_of(core, w3x) >= 0
| summarize ph3 = make_list_if(strcat(wtk, " ", w2x, " ", w3x), ok3), ph2 = make_list_if(strcat(wtk, " ", w2x), ok2)
  )
"""),
        AnalyzeStep.Extend("phrases", """| extend phrases = array_slice(array_concat(ph3, ph2), 0, 4)"""),
        AnalyzeStep.Extend("_pn", """| extend _pn = iff(array_length(namecaps) == 0, dynamic([""]), namecaps)"""),
        AnalyzeStep.Extends(["whobags", "spellbags"], """
| mv-apply cn = _pn to typeof(string) on
  (
extend p = tolower(cn)
| extend _kn = iff(isempty(cn), dynamic([""]), knownnames)
| mv-apply kn = _kn to typeof(string) on ( extend jj = iff(isempty(kn), toreal(0), jaccard_index(bigrams(p), bigrams(kn))) | top 1 by jj | project nearname = kn, plaus = jj )
| extend ti = array_index_of(toks, p)
| extend nextTok = tostring(toks[ti + 1]), prevTok = iff(ti > 0, tostring(toks[ti - 1]), "")
| extend e_mid = toreal(ti > 0)
| extend e_verb = toreal(array_index_of(verbhints, nextTok) >= 0 or nextTok endswith "ed" or nextTok endswith "ing" or nextTok == "and" or nextTok == "with")
| extend e_near = toreal(array_index_of(dynamic(["with","and","to","from","told","asked","met","saw","called","invited","about","for"]), prevTok) >= 0 or nextTok == "s")
| summarize
    whobags = make_list_if(pack("f", cn, "h", strcat("extract_all, array_index_of, jaccard_index (", nearname, " ", round(plaus, 2), ")"), "sc", min_of(toreal(1), 0.4 * plaus + 0.25 * e_mid + 0.2 * e_verb + 0.15 * e_near), "m", pack_array(cn)), isnotempty(cn) and array_index_of(peoplenames, cn) >= 0),
    spellbags = make_list_if(pack("f", strcat(cn, " may be a spelling of ", nearname), "h", strcat("extract_all, jaccard_index on letter pairs (", nearname, " ", round(plaus, 2), ")"), "sc", round(plaus, 3), "m", pack_array(cn, nearname)), isnotempty(cn) and plaus >= 0.45 and plaus < 1.0 and array_index_of(places, p) < 0 and array_index_of(lowerset(codes), p) < 0)
  )
""")
    ];

    public static readonly IReadOnlyList<AnalyzeStep> All = [.. Lets, .. Pipeline];

    private static readonly Dictionary<string, AnalyzeStep> Owner = BuildOwners();

    private static readonly Dictionary<AnalyzeStep, IReadOnlyList<string>> Needs = BuildNeeds();

    private static Dictionary<string, AnalyzeStep> BuildOwners()
    {
        var owners = new Dictionary<string, AnalyzeStep>(StringComparer.Ordinal);

        foreach (var step in All)
            foreach (string name in step.Defines)
                owners[name] = step;

        return owners;
    }

    // A name is a dependency when it appears outside a string.
    private static Dictionary<AnalyzeStep, IReadOnlyList<string>> BuildNeeds()
    {
        var needs = new Dictionary<AnalyzeStep, IReadOnlyList<string>>();
        var declared = new List<string>();

        foreach (var step in All)
        {
            string bare = WithoutLiterals(step.Kql);

            needs[step] = [.. declared
                .Where(name => Mentions(bare, name))
                .Distinct(StringComparer.Ordinal)];

            declared.AddRange(step.Defines);
        }

        return needs;
    }

    public static bool Mentions(string text, string name)
        => Regex.IsMatch(text, $@"(?<![A-Za-z0-9_]){Regex.Escape(name)}(?![A-Za-z0-9_])");

    // KQL has three literal forms and a line comment, and every one of them can hold a word that is
    // also a step's name: `dynamic(["why", ...])` is not a reference to the step called `why`.
    public static string WithoutLiterals(string kql)
    {
        var bare = new StringBuilder(kql.Length);

        for (int index = 0; index < kql.Length; index++)
        {
            char character = kql[index];

            if (character == '/' && index + 1 < kql.Length && kql[index + 1] == '/')
            {
                while (index < kql.Length && kql[index] != '\n')
                    index++;

                bare.Append('\n');
                continue;
            }

            bool verbatim = character == '@' && index + 1 < kql.Length && kql[index + 1] is '"' or '\'';

            if (verbatim)
                index++;

            if (kql[index] is not ('"' or '\''))
            {
                bare.Append(kql[index]);
                continue;
            }

            char quote = kql[index];
            index++;

            while (index < kql.Length && kql[index] != quote)
                index += !verbatim && kql[index] == '\\' ? 2 : 1;

            // A verbatim string doubles a quote to hold one, so a closing quote with another behind
            // it is not a close at all.
            while (verbatim && index + 1 < kql.Length && kql[index] == quote && kql[index + 1] == quote)
            {
                index += 2;

                while (index < kql.Length && kql[index] != quote)
                    index++;
            }
        }

        return bare.ToString();
    }

    public static AnalyzeStep? Defining(string name)
        => Owner.TryGetValue(name, out var step) ? step : null;

    public static IReadOnlyList<string> NeedsOf(AnalyzeStep step)
        => Needs.TryGetValue(step, out var names) ? names : [];

    // The steps one row needs, in pipeline order, walked back from the names its emission reads, so a
    // query carries its whole derivation and not one line more.
    public static IReadOnlyList<AnalyzeStep> Closure(IEnumerable<string> names)
    {
        var wanted = new HashSet<AnalyzeStep>();

        void Want(string name)
        {
            if (Defining(name) is not { } step || !wanted.Add(step))
                return;

            foreach (string need in NeedsOf(step))
                Want(need);
        }

        foreach (string name in names)
            Want(name);

        return [.. All.Where(wanted.Contains)];
    }

    // Every name a rendered query reads that nothing ahead of it defines; empty is the only right answer.
    // The parameters and the sentence count as defined because the renderer substitutes them as literals.
    public static IReadOnlyList<string> Unresolved(IReadOnlyList<AnalyzeStep> steps, string emission)
    {
        var defined = new HashSet<string>(StringComparer.Ordinal) { Root };
        var missing = new List<string>();

        foreach (string parameter in Parameters)
            defined.Add(parameter);

        foreach (var step in steps)
        {
            foreach (string name in NeedsOf(step).Where(name => !defined.Contains(name)))
                missing.Add(name);

            foreach (string name in step.Defines)
                defined.Add(name);
        }

        string bare = WithoutLiterals(emission);

        missing.AddRange(All
            .SelectMany(step => step.Defines)
            .Where(name => !defined.Contains(name) && Mentions(bare, name)));

        return [.. missing.Distinct(StringComparer.Ordinal)];
    }
}
