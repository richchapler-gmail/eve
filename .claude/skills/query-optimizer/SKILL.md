---
name: query-optimizer
description: The Query Optimizer's grounding, read at the start of every Query Optimizer run before any Data Explorer query is passed or turned back, and by a developer before writing one. The rules for a fast KQL query that Microsoft teaches, each with the page it comes from and what it means for eve, so a pass or a refusal cites a rule and what the query cost rather than an opinion.
---

# Query Optimizer grounding

Read this whole page before judging any query. Every query you turn back is turned back by a rule, cited by its number, such as "(K1)", beside the line of the query that breaks it and a better query. A finding that meets no rule here is an opinion and is written as one.

## Sources

All of them Microsoft's own, read on December 24, 2026.

- **Best practices for KQL queries**: The table of what to use and what not to, https://learn.microsoft.com/en-us/kusto/query/best-practices
- **materialize()**: When keeping a result pays, and its limit, https://learn.microsoft.com/en-us/kusto/query/materialize-function
- **Named expressions**: What a `let` does each time it is named, https://learn.microsoft.com/en-us/kusto/query/named-expressions
- **join**, **lookup** and **shuffle**: Which side is small, and what each does with it, https://learn.microsoft.com/en-us/kusto/query/join-operator, https://learn.microsoft.com/en-us/kusto/query/lookup-operator and https://learn.microsoft.com/en-us/kusto/query/shuffle-query
- **Query limits**, **runaway queries** and **partial query failures**: What stops a query, and how a stop looks to the caller, https://learn.microsoft.com/en-us/kusto/concepts/query-limits, https://learn.microsoft.com/en-us/kusto/concepts/runaway-queries and https://learn.microsoft.com/en-us/kusto/concepts/partial-query-failures
- **Encoding policy** and **vector search**: Vector16 and how fast closeness can be, https://learn.microsoft.com/en-us/kusto/management/alter-encoding-policy and https://techcommunity.microsoft.com/t5/azure-data-explorer-blog/optimizing-vector-similarity-search-on-azure-data-explorer/ba-p/4033082
- **What a query cost**: Its time, processor and memory, https://learn.microsoft.com/en-us/kusto/management/show-queries-command and https://learn.microsoft.com/en-us/kusto/concepts/query-resource-consumption

## Rules

- **K1 Never carry a whole set on every row; join instead**: A list made by `toscalar(... make_set ...)` and looked in, or differenced, for each row costs rows times the list, and grows as eve learns. Join on the key, `kind=leftouter` or `leftanti`, and only for the rows already kept. A `toscalar` or `in (subquery)` is for a short list (Query limits, complexity: keep those results small). On December 24, 2026, one such set in ChunkRecall.Pile took recall from 1 second to 4 in half a day and then stopped it for about half an hour.
- **K2 Read less first**: The first operators cut the rows, by the person, the time and the kind, and on the table's own columns, before any `extend`, `join`, `mv-expand` or closeness is worked out; `where predicate(expression)` rather than an `extend` and then a `where` on what it made (Best practices, reduce the data and filter on a table column).
- **K3 Carry only the columns the rest needs**: `project` early, above all before a `join`, a `materialize`, an `arg_max` or a sort. An embedding is 3,072 numbers: work out the closeness where it is read and let it go no further (Runaway queries, reduce columns; platform-a-self-join-carrying-whole-vectors-runs-data-explorer-out-of-memory).
- **K4 A name used twice is worked out twice**: A `let` is replaced by its calculation each time it is named, so one that is costly, or must give the same rows both times, and is named more than once is a `materialize` (Named expressions). One named once is not, since keeping it buys nothing.
- **K5 Cut before you keep**: Every filter and projection the readers share goes inside the `materialize`; where they differ, their `or` goes inside and each keeps its own. What is kept shares 5 GB a node with every query running, and past it the query is stopped (materialize). It does not hold for an expression rooted in `print` (platform-materialize-does-not-cache-a-print-rooted-expression).
- **K6 The small side of a join goes first, the small side of a lookup goes second**: `join` expects its left to be the smaller; `lookup` expects its right to be, and fails when that is past several tens of MB (join; lookup). Filter both sides before they meet.
- **K7 Say the kind of every join**: Left out it is `innerunique`, which drops the left side's repeated keys without a word (join). To keep rows by one column, `in` rather than a semi join, while the list is short, by K1 (Best practices).
- **K8 Never pair everything with everything**: A join on a constant, or a self join on a key many rows share, makes their product. It is allowed only where one side is a handful by its nature, such as a prompt's own words, and the query says so; otherwise bound it first, by person and kind (Query limits, memory; the self join above).
- **K9 Whole words, exact case**: `has` rather than `contains`, `==` rather than `=~`, `in` rather than `in~`, `has_cs` or `contains_cs` where the case is known, and never a search over `*`. `Col =~ "word"` rather than `tolower(Col) == "word"` (Best practices). `contains` stands only where part of a word is truly meant, and its reason is given.
- **K10 Pull a field out of a bag once**: Reading `Payload.Something` parses the bag on every row. Filter with `has` on the rare value first; a field most queries read becomes a column, filled as the row is written (Best practices, dynamic objects). A new column is a big change, so it is proposed.
- **K11 Work out once what does not change**: What every prompt works out again from rows that rarely change, the current Silver, the misread chunks, belongs in the write, an update policy or a materialized view, not in the prompt's query (Best practices, materialized views and update policies). A policy cannot call out (platform-an-update-policy-cannot-call-out).
- **K12 Embeddings are Vector16, compared by series_cosine_similarity**: A quarter of the space and quicker than the default; it takes hold for new rows, and older ones are not promised it (Encoding policy). Microsoft measured 25,000 vectors searched in 0.03 seconds, on 29 nodes, where eve has one: so closeness alone is seldom why a query over eve's few thousand is slow; look at K1, K3 and K8 first.
- **K13 Shuffle many keys, not few**: `hint.shufflekey` when a `summarize` or `join` key has very many values, about a million by Microsoft's word, or memory ran out. eve's cluster has one node, so a shuffle there needs `hint.num_partitions` to divide anything, raised a little at a time (shuffle; Best practices).
- **K14 Every query has an end**: A page's list, a log or a history takes a time range or a `top`, and what it brings back stays under 500,000 rows and 64 MB. Raising a limit is never the fix for a query that met it (Query limits; Runaway queries).
- **K15 A stopped query looks like an answer**: Data Explorer says 200 and then fails, with none or some of the rows, so every caller reads the end of the reply and throws away the whole of a failed one (Partial query failures; platform-a-query-that-runs-out-of-memory-answers-with-no-rows).
- **K16 Right before quick**: A faster query gives the same rows, or its pull request says which rows changed and why. `dcount` is an estimate and `count_distinct` is not (platform-dcount-is-an-estimate); columns written by position keep their order (platform-set-or-append-matches-columns-by-position); a union promises no order.
- **K17 Text from a person or a model is quoted, always**: It enters a query through KustoText.Quote and no other way, since a query is also a way in. A break of this is the Security Manager's at once, whatever the query costs.

## How a run uses this

- **What it costs decides, not how it looks**: Before and after, its time, processor and memory, from Data Explorer's own record or from Logs' timings, and how each grows as the rows do. Where none can be read, say "read, not measured", and name what would prove it.
- **Ask of every query**: What does it cost when eve holds ten times as much? Then K1, K3 and K8, which stop a query; K2, K4, K5 and K6, which slow it; the rest after.
- **In this order**: What runs on each prompt, then each quarter hour, each hour, each night, then the pages; a query run once, by a deploy, last.
- **On a pass**: Its name, the date, and one line saying why, the rule it came nearest to breaking.
- **On a refusal**: The rule, the line, and the better query, read by Microsoft's parser and shown to give the same rows, or said not to be shown. The Query Optimizer proposes; a developer writes the change, and whoever wrote a query never passes it.
- **On trouble**: A query whose time or memory has doubled in a day is raised that day, before it stops. A query already live stays live while it waits to be read, and the mend of an outage goes in first and is read the same day.
