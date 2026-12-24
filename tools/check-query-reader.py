#!/usr/bin/env python3
"""Tries check-queries.py on small made-up sources, since a reader that misses a query says all is well."""
import importlib.util
import pathlib
import sys

spec = importlib.util.spec_from_file_location("check_queries", pathlib.Path(__file__).with_name("check-queries.py"))
reader = importlib.util.module_from_spec(spec)
spec.loader.exec_module(reader)

BEFORE = '''namespace maas.Data;
public static class Rows
{
    public const string Plain = "a | b";
    // How many.
    public static string Count(string user) => $"Turns | where UserId == {Quote(user, "x}")} | count";
    public static (string One, int Two) Pair<T>(T value) where T : class { return ("Turns\\n| take 5", 5); }
    public static string Loud { get; } = @"Turns ""a""
| project A";
    public static string Raw(int most) => $$"""
        Turns | extend B = "{" | top {{most}} by B
        """;
    private static char Mark() => '"';
    private static string Helper(string column) => $"iff({column} == 1, 2, 3)";
}
'''


def prints(source, name="Rows.cs"):
    return {called: reader.fingerprint(words) for called, words in reader.queries_in(name, source).items()}


before = prints(BEFORE)
cases = [
    ("every way a string can hold a query is read, a helper's piece of one too, and a plain bar is not a query",
     sorted(before) == ["Rows.Count", "Rows.Helper", "Rows.Loud", "Rows.Pair", "Rows.Raw"]),
    ("a comment and spacing change nothing", prints(BEFORE.replace("// How many.", "// How many there are.\n\n")) == before),
    ("a changed query is a changed query, and its neighbours are not",
     [called for called, mark in prints(BEFORE.replace("take 5", "take 50")).items() if mark != before[called]] == ["Rows.Pair"]),
    ("a change inside a string's spacing counts, since it may be the query's own", prints(BEFORE.replace("| count", "|  count")) != before),
    ("a function in a schema script is read by its name",
     list(prints(".create table T (A:string)\n.create-or-alter function with (folder = \"graph\") find_rows(a:string) {\n\tT | where A == a\n}\n", "s.kql")) == ["find_rows"]),
]
for said, held in cases:
    print(f"{'passed' if held else 'FAILED'}: {said}")
sys.exit(0 if all(held for _, held in cases) else 1)
