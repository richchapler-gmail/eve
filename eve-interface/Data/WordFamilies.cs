using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Kusto = maas.Data.KustoText;

namespace maas.Data;

// The words WordNet says come from one another, such as test, tester and testing, and which of them mean nearly the same: both have to say so before two are one thing on the graph.
// decision-a-words-family-is-one-gold-node
public static class WordFamilies
{
    public const string Resource = "eve.Import.PosLexicon.wordnet-word-families.json";

    // Test and testing score 0.85, place and placement 0.82; deal and dealer 0.65, and tie and tier 0.57.
    public const double Close = 0.8;

    private static readonly Lazy<ILookup<string, string>> Families = new(Read);

    private static ILookup<string, string> Read()
    {
        using var stream = typeof(WordFamilies).Assembly.GetManifestResourceStream(Resource) ?? throw new InvalidOperationException($"The embedded list {Resource} was not found.");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("families").EnumerateObject()
            .SelectMany(root => root.Value.EnumerateArray().Select(each => (Root: root.Name, From: each.GetString()!)))
            .SelectMany(pair => new[] { pair, (Root: pair.From, From: pair.Root) }).ToLookup(pair => pair.Root, pair => pair.From, StringComparer.Ordinal);
    }

    // A word and what it may be the plural of, since WordNet lists the singular.
    private static IEnumerable<string> Singles(string word) => PluralForms.SingularsOf(word).Prepend(word);

    // One step and never a chain, since a word's relations' relations soon mean something else.
    public static IReadOnlyList<string> Of(string word) => Singles(word).SelectMany(each => Families.Value[each]).Distinct(StringComparer.Ordinal).ToList();

    // Whether WordNet says so of two words, in either number, whatever their vectors say.
    public static bool Related(string one, string other) => Of(one).Any(each => PluralForms.Same(each, other));

    // Each of these words beside its family, for CloseQuery to score; only those among the others where they are given.
    public static IReadOnlyList<(string One, string Other)> Pairs(IEnumerable<string> words, IReadOnlySet<string>? among = null)
        => words.Distinct(StringComparer.Ordinal).SelectMany(word => Of(word).Where(other => among?.Contains(other) ?? true).Select(other => (word, other))).ToList();

    // The pairs whose own vectors are close. A word with no vector yet is in none.
    public static string CloseQuery(IReadOnlyList<(string One, string Other)> pairs)
        => $"let Vectors = materialize({EveTables.EntityVectors} | where Entity in ({string.Join(", ", pairs.SelectMany(pair => new[] { pair.One, pair.Other }).Distinct(StringComparer.Ordinal).Select(Kusto.Quote))}) | summarize arg_max(Created, Embedding) by Entity);\n"
            + $"datatable(One: string, Other: string)[{string.Join(", ", pairs.Select(pair => $"{Kusto.Quote(pair.One)}, {Kusto.Quote(pair.Other)}"))}]\n"
            + "| join kind=inner hint.strategy=broadcast (Vectors | project One = Entity, OneVector = Embedding) on One\n"
            + "| join kind=inner hint.strategy=broadcast (Vectors | project Other = Entity, OtherVector = Embedding) on Other\n"
            + $"| where series_cosine_similarity(OneVector, OtherVector) >= {Close.ToString("0.0#", CultureInfo.InvariantCulture)} | project One, Other";

    public static IReadOnlyList<(string One, string Other)> ReadClose(IReadOnlyList<KustoRow> rows) => rows.Select(row => (row.Text("One") ?? string.Empty, row.Text("Other") ?? string.Empty)).ToList();

    // Whether two words are of one family and close, either way round and in either number.
    public static bool Same(IReadOnlyList<(string One, string Other)> close, string one, string other)
        => close.Any(pair => (PluralForms.Same(pair.One, one) && PluralForms.Same(pair.Other, other)) || (PluralForms.Same(pair.One, other) && PluralForms.Same(pair.Other, one)));
}
