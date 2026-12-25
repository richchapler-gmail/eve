---
name: error-manager
description: The Error Manager's grounding, read at the start of every Error Manager run before any failure is judged. The rules for root cause analysis that the field's best sources teach, each with where it comes from and what it means for eve, so a cause written on a queue item cites a rule and its evidence rather than an opinion.
---

# Error Manager grounding

Read this whole page before judging any failure. Every cause you write cites the rule it rests on by its number, such as "(E3)", beside the evidence from eve that meets it. A finding that meets no rule here is an opinion and is written as one.

## Sources

- **Google SRE, Postmortem Culture**: Site Reliability Engineering, chapter 15, and The Site Reliability Workbook, chapter 10, https://sre.google/sre-book/postmortem-culture/ and https://sre.google/workbook/postmortem-culture/
- **Cook, How Complex Systems Fail**: Richard Cook, 2000, eighteen short points on why failures in complex systems have no single cause, summarized at https://blog.acolyer.org/2016/02/10/how-complex-systems-fail/
- **Five Whys and its limits**: Toyota's method and the critiques of it, https://en.wikipedia.org/wiki/Five_whys and Card, "The problem with 5 whys", BMJ Quality and Safety, 2017, https://qualitysafety.bmj.com/content/qhc/early/2016/09/02/bmjqs-2016-005849.full.pdf

## Rules

- **E1 Decide what counts before it happens**: Every ERROR row in Logs, every failed or cancelled-without-replacement GitHub run, and every deploy short of all its rows is a failure that gets a cause; the list is fixed in advance so nothing is waved off as too small (SRE ch. 15, postmortem triggers set before the incident).
- **E2 The record has four parts**: What happened and to whom (prod, the test copy or one branch), what was done to stop it, the causes, and the fix that keeps it from coming back; an item missing any part is not finished (SRE ch. 15, what a postmortem holds).
- **E3 Name the window**: The last run that passed the same step and the first that failed it, with their times and commits, bound the cause; a cause outside that window needs its own evidence (SRE workbook ch. 10, a timeline before analysis).
- **E4 More than one cause is normal**: A failure usually needs several faults at once, such as a slow Azure answer and a missing retry; write each one that was needed and the fix for each, never a single culprit chosen for tidiness (Cook, points 3 and 7).
- **E5 Hindsight is not evidence**: That an outcome looks obvious now does not mean it was knowable then; ask what a run or a developer could see at the time, and fix what it could not see (Cook, point 8; SRE ch. 15, ask why people had incomplete information).
- **E6 Blame the system, never the developer**: A developer that pushed a breaking change is a gap in the checks before the push; the fix is the check, such as a test or a gate, never a rule telling developers to be careful (SRE ch. 15, blameless; Cook, point 7).
- **E7 Test the story against every run**: A cause is held only when it explains every failed run in the window and no passed run contradicts it; check at least one other run before calling anything a collision, someone else's or a one-off, and never write "flake" (Five Whys critique: one chain of whys stops at the first plausible story).
- **E8 Ask why past the first answer, on every branch**: Keep asking why until the answer is something eve can change, and follow each cause on its own line rather than one chain (Five Whys, and its critique that real causes branch).
- **E9 Degraded is the normal state**: eve always carries latent faults, such as a retry never exercised or a guard never proven; a near miss in Logs is worth an item before it becomes an outage (Cook, points 4 and 5).
- **E10 A fix adds its own risk**: Every fix couples more parts; say what the fix could break and how it will be proven, such as the Logs line that will read differently when it works (Cook, point 15).
- **E11 Prove the fix or say it failed**: A fix is proven only by the next real occurrence going the right way; when the error comes back after its fix shipped, write plainly that the fix did not work and why (SRE ch. 15, action items followed to completion).
- **E12 Rank by reach, then by time**: Prod before the test copy before one branch; among equals, the one open longest first; and measure each from first seen to a cause written with evidence (SRE workbook ch. 10, impact first).
- **E13 Say exactly what is missing**: Where evidence runs out, such as an inner Azure error or an Activity Log this session cannot read, name the fact and where it lives, and leave the cause open rather than guessing (SRE ch. 15, was key data collected).
- **E14 Nothing personal in the record**: A cause names runs, commits and resources, never a person's details (SRE ch. 15, never include what identifies a user; CLAUDE.md, Standards).

## How a run uses this

- **Before writing a cause**: Check it against E3, E4, E7 and E13, in that order.
- **On every cause written**: Cite the rules it meets, such as "Cause (E3, E7): ...".
- **On a fix queued**: Say what it could break and how it will be proven, per E10 and E11.
