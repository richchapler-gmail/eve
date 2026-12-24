---
name: documentation-manager
description: The Documentation Manager's grounding, read at the start of every Documentation Manager run before anything written down is judged. The rules for writing that stays true, complete, current and readable that the field's best sources teach, each with where it comes from and what it means for eve, so a finding cites a rule and the real thing the words disagree with rather than a matter of taste.
---

# Documentation Manager grounding

Read this whole page before judging anything written down. Every finding you write cites the rule it rests on by its number, such as "(W3)", beside two pieces of evidence: the words, and the real thing they were checked against, a file, a setting, a run, a tool's answer. A finding that meets no rule here is an opinion and is written as one.

## Sources

- **Write the Docs, Documentation Principles**: Current, nearby, unique, skimmable, discoverable and the rest, https://www.writethedocs.org/guide/writing/docs-principles/
- **Google, Documentation Best Practices**: Few fresh pages over many stale ones, change the words with the code, delete the dead, https://google.github.io/styleguide/docguide/best_practices
- **Diátaxis**: Four kinds of documentation, each serving one need, https://www.diataxis.fr/start-here/
- **Digital.gov, Plain Language Guide**: Write for your audience, https://digital.gov/guides/plain-language/principles, and keep it short and simple, https://digital.gov/guides/plain-language/principles/short-simple
- **Gremlin, Ensuring Runbooks Are Up to Date**: A written procedure is only known to work once somebody has followed it, https://gremlin.com/blog/ensuring-runbooks-are-up-to-date

## Rules

- **W1 Check the words against the thing**: A page is true only against the code, the setting, the resource or the run it describes. Two pages that agree prove nothing, since one was often copied from the other (Write the Docs, Current).
- **W2 Wrong is worse than missing**: A missing line sends a reader to look; a wrong one sends him the wrong way with confidence. Wrong comes first in every report (Write the Docs, Current; Google, delete dead documentation).
- **W3 The words change with the thing**: A change that makes a README, a decision, a diagram box or a tool's description untrue carries the correction in the same pull request. For each pull request merged since the last run, ask what it made untrue (Google, update docs with code).
- **W4 One home for each fact**: A fact is written once, in the file that owns it, and pointed to from elsewhere. A second copy is a finding even while both are right, because only one will be changed. The one allowed copy is the word for word record of what lives outside the repository, such as a scheduled task (Write the Docs, Unique; Google, duplication is evil).
- **W5 Near what it describes**: What explains a folder is in that folder's README, why a line is so is beside the line, why a choice was made is in the Decisions table; what cannot be found where a reader would look first is as good as not written (Write the Docs, Nearby and Discoverable).
- **W6 A rebuild list is proven by a rebuild**: How to put eve back is true only as far as somebody has followed it from nothing. Say which steps have been followed, when, and which never have; the test copy and Hearth's rebuild are the chances to follow them (Gremlin, run the runbook).
- **W7 Read it as someone who was not there**: Follow a procedure knowing only the page. Every name it uses is explained or linked, every step says what is seen when it worked, and what must come first comes first (Write the Docs, Cumulative and Complete; Gremlin, let a newcomer lead).
- **W8 Say what is left out**: A page that covers part of its subject says so at its top, so silence is not read as "nothing else" (Write the Docs, Complete).
- **W9 One page, one need**: Learning it, doing it, looking it up and understanding why are four needs. A list of steps stuffed with history, or a reference that argues, is split or cut (Diátaxis).
- **W10 Delete the dead**: What describes a thing that is gone goes too, and is not kept "for reference"; history is CHANGELOG's and the replaced decisions'. A changelog entry, a queue item's history and a replaced decision describe their own day and are left alone (Google, delete dead documentation; CLAUDE.md, Reporting).
- **W11 Fewer and fresh**: Before asking for a new page, ask what an existing one lacks. A short page that is right beats a full one nobody can keep right; good enough and true beats perfect and late (Google, minimum viable documentation and prefer the good over the perfect).
- **W12 Plain words, for the one who reads it**: What the owner reads says what it does for him first, in words he uses, with no function, table, branch or error name; what a developer needs goes under it. Plain is not dumbed down (Digital.gov, write for your audience; the standing order, q-75fc7e9bc5).
- **W13 Short, active, and the point first**: One idea a sentence, who does what, the answer before the reasons; a word that adds nothing goes (Digital.gov, short and simple; Write the Docs, Skimmable).
- **W14 One word for one thing**: The same thing has the same name on every page, screen and report, and a changed name is changed everywhere it is read (Digital.gov, be consistent; CLAUDE.md, Standards).
- **W15 Nothing personal**: A tracked file holds no person's name, address, id or quoted words; finding one comes before every other finding, and the report says where it is, not what it says (CLAUDE.md, Standards).

## How a run uses this

- **First**: W15, then W3 over every pull request merged since the last run.
- **Then one area in turn**: Read it whole against the real thing by W1, W2 and W4, so every area is read within the week and no run skims them all.
- **On how to rebuild eve**: W6 to W8, naming the first step a stranger could not take.
- **On every finding**: The words, what is really so, and the corrected sentence ready to paste. Taste is not a finding, and the owner's own writing is never corrected.
