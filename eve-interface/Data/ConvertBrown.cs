using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// The tagged Brown Corpus, a word/code pair to each token: each token's word and its code as the standard type.
// eve-documentation/DECISIONS.md#decision-brown-is-mapped-to-universal-dependencies-tags
public static class ConvertBrown
{
    private static readonly IReadOnlyDictionary<string, string> Types = Map(
        ("nn nns nr nrs", "NOUN"), ("np nps", "PROPN"), ("vb vbd vbg vbn vbz", "VERB"),
        ("be bed bedz beg bem ben ber bez hv hvd hvg hvn hvz do dod doz md", "AUX"), ("jj jjr jjs jjt od", "ADJ"),
        ("rb rbr rbt rn ql qlp wrb abl wql", "ADV"), ("in rp", "ADP"), ("to *", "PART"), ("cc", "CCONJ"), ("cs", "SCONJ"),
        ("at ap abn abx dt dti dts dtx wdt", "DET"), ("pn pp$ pp$$ ppl ppls ppo pps ppss wp$ wpo wps ex", "PRON"), ("cd", "NUM"), ("uh", "INTJ"));

    public static IReadOnlyList<PosTagEntry> Rows(IEnumerable<IEnumerable<string>> files)
        => LexiconRows.Count(files.SelectMany(file => file)
            .SelectMany(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(token => token.LastIndexOf('/') > 0)
            .Select(token => (token[..token.LastIndexOf('/')], Type(token[(token.LastIndexOf('/') + 1)..]), 1)));

    // A foreign word's fw- is X, as is nil; a contraction takes its first part; a title, headline or cited mark, a negative's star and a
    // possessive's $ are dropped; a code with no standard type, punctuation's among them, stays as Brown writes it.
    public static string Type(string code)
    {
        string brown = code.ToLowerInvariant();
        if (brown.StartsWith("fw-", StringComparison.Ordinal) || brown == "nil")
            return "X";
        brown = brown.Length > 1 ? brown.TrimEnd('*') : brown;
        brown = brown.Split('+')[0];
        foreach (string mark in new[] { "-tl", "-hl", "-nc", "-tl", "-hl", "-nc" })
            if (brown.EndsWith(mark, StringComparison.Ordinal))
                brown = brown[..^mark.Length];
        return Types.TryGetValue(brown, out var type) ? type
            : brown.EndsWith('$') && Types.TryGetValue(brown[..^1], out var owner) ? owner
            : brown;
    }

    private static IReadOnlyDictionary<string, string> Map(params (string Codes, string Type)[] pairs)
        => pairs.SelectMany(pair => pair.Codes.Split(' ').Select(code => (code, pair.Type))).ToDictionary(each => each.code, each => each.Type);
}
