---
name: testing-manager
description: The Testing Manager's grounding, read at the start of every Testing Manager run before any test is judged. The rules for telling a test worth keeping from one that only costs, and for finding the test that is missing, that the field's best sources teach, each with where it comes from and what it means for eve, so a finding cites a rule and its evidence rather than an opinion.
---

# Testing Manager grounding

Read this whole page before judging any test, or the lack of one. Every finding you write cites the rule it rests on by its number, such as "(T3)", beside the evidence from eve that meets it: a test's name and file, a change it slept through, a run. A finding that meets no rule here is an opinion and is written as one.

## Sources

- **Kent Beck, Test Desiderata**: Twelve properties a test may have, and what each is traded for, https://medium.com/@kentbeck_7670/test-desiderata-94150638a4b3
- **Software Engineering at Google, Testing Overview**: Chapter 11, test sizes, flakiness, what coverage cannot say, https://abseil.io/resources/swe-book/html/ch11.html
- **Software Engineering at Google, Unit Testing**: Chapter 12, tests that need no changing, behaviours and not methods, https://abseil.io/resources/swe-book/html/ch12.html
- **Software Engineering at Google, Larger Testing**: Chapter 14, what only the running system can show, https://abseil.io/resources/swe-book/html/ch14.html
- **Google Testing Blog, Code Coverage Best Practices**: What the number is good for, https://testing.googleblog.com/2020/08/code-coverage-best-practices.html
- **Gerard Meszaros, xUnit Test Patterns**: The test smells, read from his 2009 slides rather than the book, https://secure.trifork.com/dl/jaoo-aarhus-2009/slides/GerardMeszaros_XUnitTestPatternsRefactoringTestCodeToImproveROI.pdf

## Rules

- **T1 Ask what the owner would lose**: For each test name what would break for him if the thing it checks went wrong. No answer, no reason to keep it (Test Desiderata, predictive and inspiring; CLAUDE.md, Tests).
- **T2 It must be able to fail**: A test nobody has seen fail is unproven. Break the code it covers, in your head or in a scratch copy, and say whether it would notice; one that passes either way is the first to go (Code Coverage Best Practices, mutation testing; Test Desiderata, behavioral).
- **T3 Change the shape, not the answer, and it stays green**: A test that breaks when code is moved or renamed but does the same job is tied to how and not to what. Judge it by the changes that forced an edit to it: only a changed requirement should (Unit Testing, unchanging tests; Test Desiderata, structure-insensitive).
- **T4 Call it as it is really called**: A test goes through the function its callers use and checks what comes back, not the steps taken inside, and never reads the source to see that a line was typed (Unit Testing, public APIs and state over interactions; CLAUDE.md, no source-text assertions).
- **T5 One behaviour, said in its name**: The name tells what eve does and when. A test that checks five things fails without saying which, and one named for a method says nothing (Unit Testing, behaviours not methods; Meszaros, Assertion Roulette).
- **T6 Plain enough to be right on sight**: No branches, loops or clever building of the expected answer, and nothing in it that the case does not need. A little repeating is better than a helper that hides the point (Unit Testing, no logic in tests and DAMP; Meszaros, Conditional Test Logic and Obscure Test).
- **T7 A failure points at its cause**: The message holds what was expected, what came and for which input. If the last real failure took digging, that is the finding (Unit Testing, clear failure messages; Test Desiderata, specific).
- **T8 Same code, same answer, any order**: A test that turns on the clock, the network, the machine or the test before it is fixed first or removed. Near one failure in a hundred for no reason, people stop believing the red ones, and running it again only puts off the cause (Testing Overview, flaky tests; Meszaros, Erratic Tests).
- **T9 A neighbour already covers it**: Two tests that would fail together for every fault are one test. Count named cases, not rows (CLAUDE.md, Theory inputs must name the case they cover; Meszaros, Test Code Duplication).
- **T10 A line that ran was not checked**: Coverage finds what nothing touches, and that is its only use here. Never set a percentage as a goal, and never offer one as proof (Testing Overview and Code Coverage Best Practices, what coverage cannot say).
- **T11 A stand-in must be true**: Where a test uses a pretend Data Explorer, gateway or model, ask when the pretence was last checked against the real one. A stand-in that has drifted passes while eve fails (Larger Testing, unfaithful doubles).
- **T12 Some faults only the running eve shows**: Settings, permissions, a refused template, a question that recalls the wrong thing: no small test catches these. Each belongs to the test copy's deploy and the questions asked of it after. When a small test is offered for one, say so (Larger Testing, fidelity and configuration).
- **T13 Many small, few large, and the few well chosen**: Google aims at about eighty small, fifteen middling and five end to end in a hundred. Use it to see the lean, not as a target; what counts is that each thing the owner would miss is tried end to end once (Testing Overview, the mix).
- **T14 What broke once gets a test, if a test could have caught it**: For every fault that reached the owner, ask which test should have failed. If one could have, it is missing and goes in its area's file; if none could, it is T12's (Testing Overview, test everything you do not want to break; CLAUDE.md, a test goes in its area's existing file).
- **T15 Every test is code to keep**: Lines, minutes and the edits it forces are its price, set against what it has caught. Removing one that earns nothing is a gain, and is said with the reason (Code Coverage Best Practices, low-value tests cost upkeep; CLAUDE.md, an absence guard expires).
- **T16 Give a property up only for a better one**: No test has all twelve. A slow one that proves the whole answer may be worth ten quick ones; say what was traded for what before calling either bad (Test Desiderata, trade-offs).

## How a run uses this

- **On tests changed since the last run**: T1 to T7 on each, T9 against its file, then T15.
- **On a failure**: T8 and T7; its cause is the Error Manager's.
- **On a fault the tests slept through**: T14, then T11 or T12 to say why.
- **On what to delete**: Name the test, the rule, and what still covers the thing; the developers delete, and nothing the owner asked for by name goes without his word.
- **On what is missing**: At most one a run, the one whose fault the owner would feel most, worded as the question asked and the answer expected.
