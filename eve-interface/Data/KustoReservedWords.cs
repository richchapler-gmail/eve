using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// Names a `let` may not take, checked in the unit suite because Kusto refuses one with a bare General_BadRequest
// that names no token. eve-documentation/DECISIONS.md#platform-kusto-keywords-cannot-be-let-names
public static class KustoReservedWords
{
    // Lower-cased because KQL is case-sensitive. Not the whole grammar: a name missing here is still caught by the
    // deploy, and a name wrongly here fails a build rather than a deploy, which is the safe direction.
    private static readonly HashSet<string> Words = new(StringComparer.Ordinal)
    {
        "last",
        "first",

        // Tabular operators. A `let` taking one of these names collides with the operator itself.
        "and", "as", "between", "by", "consume", "contains", "count", "datatable", "declare",
        "distinct", "evaluate", "extend", "externaldata", "facet", "filter", "find", "fork",
        "getschema", "has", "in", "invoke", "join", "let", "limit", "lookup", "materialize",
        "mvexpand", "not", "of", "on", "or", "order", "parse", "partition", "print", "project",
        "range", "reduce", "render", "restrict", "sample", "scan", "search", "serialize", "set",
        "sort", "summarize", "take", "top", "union", "view", "where", "with",

        // Scalar type names, which are also cast functions.
        "bool", "boolean", "date", "datetime", "decimal", "dynamic", "float", "guid", "int",
        "int64", "int8", "long", "real", "string", "time", "timespan", "uniqueid",

        // Literals and the words that modify a sort.
        "asc", "desc", "false", "null", "nulls", "true",

        // Entity words, which name things a query can address.
        "cluster", "database", "table",

        // Words that appear as named arguments and modifiers.
        "from", "kind", "step", "to",

        // From learn.microsoft.com/kusto/query/kql-quick-reference and .../schema-entities/entity-names.
        // The join kinds, which are keywords in the `kind =` position of a join.
        "fullouter", "inner", "innerunique", "leftanti", "leftantisemi", "leftouter", "leftsemi",
        "rightanti", "rightantisemi", "rightouter", "rightsemi",

        // Operator modifiers the docs name in `parse`, `search` and `summarize`.
        "flags", "hint", "others", "regex", "relaxed", "simple",

        // Scalar functions the quick reference lists; a let taking one of these names shadows it.
        "ago", "bin", "case", "format_datetime", "toscalar", "typeof",

        // Every keyword Kusto.Language's parser refuses as a let name, read from its SyntaxKind list; QueueQuery's `let latest` failed every run.
        "accumulate", "and", "anomalychart", "areachart", "as", "asc", "bagexpansion", "barchart", "between",
        "boolean", "by", "byte", "cachingpolicy", "callout", "cancel", "card", "char", "columnchart", "contains",
        "contains_cs", "containscs", "cycles", "dataexport", "datascope", "datatable", "date", "datetime", "decimal",
        "decodeblocks", "desc", "double", "dynamic", "earliest", "encodingpolicy", "endswith", "endswith_cs",
        "expandoutput", "extent_tags_retention", "external_data", "externaldata", "find", "first", "flags", "float",
        "force_remote", "harddelete", "hardretention", "has", "has_all", "has_any", "has_cs", "hasprefix",
        "hasprefix_cs", "hassuffix", "hassuffix_cs", "hotcache", "in", "int", "int16", "int32", "int64", "int8",
        "invoke", "isfuzzy", "journal", "kind", "ladderchart", "last", "latest", "like", "likecs", "linechart",
        "long", "materialize", "mdm", "missing", "nooptimization", "notcontains", "notcontainscs", "notlike",
        "notlikecs", "of", "or", "others", "pathformat", "piechart", "pivotchart", "print", "project", "queries",
        "query_results", "real", "relaxed", "restricted_view_access", "row_level_security", "rowstore",
        "rowstore_references", "rowstore_sealinfo", "rowstorepolicy", "rowstores", "sample", "scatterchart", "seal",
        "seals", "search", "set", "shards", "simple", "softdelete", "softretention", "sql", "stackedareachart",
        "startswith", "startswith_cs", "statistics", "storedqueryresultcontainers", "string", "tablepurge", "time",
        "timechart", "timeline", "timepivot", "timespan", "title", "to", "toscalar", "totable", "treemap", "uint",
        "uint16", "uint32", "uint64", "uint8", "ulong", "union", "uniqueid", "unrestrictedviewers", "verbose",
        "viewers", "views", "where", "with_itemindex", "with_match_id", "with_source", "with_step_name", "withsource",
        "writeaheadlog",
    };

    // A name may not be bound with `let`. Exposed so a test can say WHICH word it objected to.
    public static bool IsReserved(string name)
        => !string.IsNullOrEmpty(name) && Words.Contains(name);

    // The lookbehind keeps `completed` from reading as a `let`; a function declaration binds its name in the
    // same position, so only the name is matched, not the shape of what follows.
    private static readonly Regex Bindings = new(
        @"(?<![A-Za-z0-9_])let\s+([A-Za-z_][A-Za-z0-9_]*)\s*=",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IReadOnlyList<string> BoundNames(string? kql)
        => string.IsNullOrWhiteSpace(kql)
            ? []
            : Bindings.Matches(kql).Select(match => match.Groups[1].Value).ToList();

    // The names a block of KQL binds that it may not. Empty is the passing answer.
    public static IReadOnlyList<string> ReservedNamesBound(string? kql)
        => BoundNames(kql).Where(IsReserved).Distinct(StringComparer.Ordinal).ToList();
}

