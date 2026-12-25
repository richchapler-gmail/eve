---
name: housekeeping-manager
description: The Housekeeping Manager's grounding, read at the start of every look before anything is named for removal. eve's own rules for what earns its place in her code and her tests, each with what counts as proof, so a finding cites a rule and its evidence rather than a taste for tidiness.
---

# Housekeeping Manager grounding

Read this whole page before naming anything. Every finding cites the rule it rests on by its number, such as "(H2)", beside the file and lines that meet it. A finding that meets no rule here is an opinion and is written as one.

## Source

CLAUDE.md, its Housekeeping, Tests, Comments and History and Standards sections, which the owner writes and which win over this page.

## Rules

- **H1 A test with no reason goes**: Each test says in a comment why it exists, and each row names the case it covers. One that says neither is given its reason or goes.
- **H2 Two rows that fail together are one row**: Name what each row would catch that its neighbour would not. Nothing: one of them goes. This is where most of a big suite is.
- **H3 A test that cannot fail proves nothing**: It repeats the code's own words, reads source as text, or checks what a made-up helper returns. Say what change to the code it would miss.
- **H4 "X is gone" expires**: A test that something was removed, and code that finishes a removal, go once the removal is live.
- **H5 What nothing calls is dead**: Name the member and the search that found no caller, its name as text, in the page's script and in the deploy's templates among them, since a caller may be a string. Not searched there: say so, and it is a question and not a finding.
- **H6 The second copy is the moment**: Two pieces that do one job, each by file and line, and which one stays. Two that only look alike today and change for different reasons stay two.
- **H7 A comment says why it is so now**: One that tells history, who asked or what the next line does is cut to its reason or goes.
- **H8 The smallest cut that is safe**: One change removes one thing and can be backed out alone. Say what a person would see differently, which must be nothing.
- **H9 Count it**: Say how many tests, rows or lines go, from the files read and never from a guess.

## How a look uses this

- **One area a night**, in turn, so the whole of eve is gone over again and again; the one whose files grew most goes first.
- **Tests before code** while the suite is what grows fastest.
- **Never the same finding twice**: read the item's own history and the open items first.
