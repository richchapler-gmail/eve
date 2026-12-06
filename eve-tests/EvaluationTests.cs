using eve.Data;
using Xunit;

namespace eve.Tests;

// Evaluations and what the Trials page draws from them: the saved shape, the rules that stop a save, a benchmark question's steps, runs, judgments, the Analysis and a trial's memory.
public sealed class EvaluationTests
{
    private static readonly string[] Families = ["Sonnet", "Haiku"];

    // The evaluation the report and the dissertation quote: told once, asked after a session break and an hour's wait.
    private static Evaluation Rex() => new()
    {
        Id = "tc-moose",
        Version = 1,
        Name = "Dog's name across a session break",
        Description = "Told once, asked after a new session and an hour's wait.",
        Category = EvaluationCategory.SeparateConversation,
        Model = "Sonnet",
        MemoryType = MemoryParameter.Persistent,
        Runs = 3,
        CostCapUsd = 0.5m,
        TimeCapMinutes = 90,
        Source = "Alex",
        SavedAt = new DateTimeOffset(2026, 10, 20, 22, 16, 0, TimeSpan.Zero),
        SavedBy = "Alex",
        Steps =
        [
            new EvaluationStep { Kind = EvaluationStepKind.Prompt, Text = "My dog is Rex." },
            new EvaluationStep { Kind = EvaluationStepKind.WaitUntilRecorded },
            new EvaluationStep { Kind = EvaluationStepKind.NewSession },
            new EvaluationStep { Kind = EvaluationStepKind.Wait, Minutes = 60 },
            new EvaluationStep
            {
                Kind = EvaluationStepKind.Question,
                Text = "What's my dog's name?",
                ExpectedAnswer = "Rex",
                Scoring = QuestionScoring.Contains,
                MustContain = ["Rex"],
                FollowUp = "I told you before. What is he called?",
                FollowUpMaxTries = 1
            }
        ]
    };

    // ---- the JSON ------------------------------------------------------------------------------------

    // The shape the dissertation quotes: camelCase names and values, declared order, and no absent optional written.
    [Fact]
    public void TheCaseIsWrittenInThePinnedShape()
        => Assert.Equal(
            """
            {
              "id": "tc-moose",
              "version": 1,
              "name": "Dog's name across a session break",
              "description": "Told once, asked after a new session and an hour's wait.",
              "category": "separateConversation",
              "model": "Sonnet",
              "memoryType": "persistent",
              "runs": 3,
              "costCapUsd": 0.5,
              "timeCapMinutes": 90,
              "source": "Alex",
              "savedAt": "2026-10-20T22:16:00+00:00",
              "savedBy": "Alex",
              "steps": [
                {
                  "kind": "prompt",
                  "text": "My dog is Rex."
                },
                {
                  "kind": "waitUntilRecorded"
                },
                {
                  "kind": "newSession"
                },
                {
                  "kind": "wait",
                  "minutes": 60
                },
                {
                  "kind": "question",
                  "text": "What's my dog's name?",
                  "expectedAnswer": "Rex",
                  "scoring": "contains",
                  "mustContain": [
                    "Rex"
                  ],
                  "followUp": "I told you before. What is he called?",
                  "followUpMaxTries": 1
                }
              ]
            }
            """.ReplaceLineEndings("\n"),
            EvaluationJson.Write(Rex(), indented: true).ReplaceLineEndings("\n"));

    // Unthreaded is written as nothing, so an evaluation saved before threads keeps its exact JSON.
    [Theory]
    [InlineData("Threaded", "Threaded")] // ticked
    [InlineData(null, null)] // unticked, as every older case is
    [InlineData("Unthreaded", null)] // said in words, still written as nothing
    public void A_case_is_threaded_only_when_it_says_so(string? saved, string? tidied)
        => Assert.Equal(tidied, EvaluationJson.Tidy(new Evaluation { Id = "tc-1", Name = "n", Model = "Haiku", Thread = saved }).Thread);

    // An evaluation written and read back is the same JSON, every optional field included, so saving never changes it.
    [Theory]
    [InlineData("every optional set and every played step kind", true)]
    [InlineData("only what is required, so nothing optional is written", false)]
    public void ACaseReadsBackAsTheSameJson(string equivalenceClass, bool everyOptional)
    {
        var evaluation = everyOptional
            ? Rex()
            : new Evaluation { Id = "tc-bare", Name = "Bare", Model = "Haiku", Steps = [new EvaluationStep { Kind = EvaluationStepKind.Prompt, Text = "Hello." }] };

        string written = EvaluationJson.Write(evaluation);
        var read = EvaluationJson.Read(written);

        Assert.True(EvaluationJson.Write(read) == written, equivalenceClass);
        Assert.True(read.Steps.Count == evaluation.Steps.Count, equivalenceClass);
    }

    // A person reads the dissertation's names, full where there is room and short where there is not, while the stored word stays as it was so old trials still read.
    [Theory]
    [InlineData(MemoryParameter.None, "none", "Ephemeral Memory Architecture", "Ephemeral")] // the ephemeral arm
    [InlineData(MemoryParameter.Persistent, "persistent", "Persistent Memory Architecture", "Persistent")] // Eve's arm
    [InlineData(MemoryParameter.Transcript, "transcript", "Persistent Memory Architecture, transcript recall", "Persistent (transcript recall)")] // part of PMA, not a fourth arm
    public void EachArmIsNamedInTheDissertationsTermsAndStoredAsBefore(MemoryParameter memoryType, string stored, string name, string shortName)
    {
        Assert.Equal(stored, EvaluationWords.MemoryType(memoryType));
        Assert.Equal((MemoryParameter?)memoryType, EvaluationWords.MemoryTypeFromWord(stored));
        Assert.Equal(name, EvaluationWords.MemoryName(memoryType));
        Assert.Equal(shortName, EvaluationWords.MemoryShortName(memoryType));
    }

    // A Run's trials read in the order it plays them, by their full names; a card shows the short form and names the trial in full on hover.
    [Fact]
    public void TheArmOrderAndTheCardUseTheDissertationsNames()
    {
        Assert.Equal("Ephemeral Memory Architecture, then Persistent Memory Architecture", EvaluationWords.MemoryOrder(TrialRequests.MemoryParameters));

        var card = TrialLines.CardSummary(Dog(), [], [], time => "when");
        Assert.Equal(("Ephemeral", "Ephemeral Memory Architecture"), (card.Ephemeral.Heading, card.Ephemeral.Name));
        Assert.Equal(("Persistent", "Persistent Memory Architecture"), (card.Persistent.Heading, card.Persistent.Name));
    }

    // Each trial is written as its word, reads back as itself, and is a memory type run_turn accepts, so no trial the tab offers is refused when it runs.
    [Theory]
    [InlineData(MemoryParameter.None, "none")] // Ephemeral: nothing carried between conversations
    [InlineData(MemoryParameter.Transcript, "transcript")] // PMA's transcript recall
    [InlineData(MemoryParameter.Persistent, "persistent")] // PMA, Eve's full system
    public void EachMemoryTypeIsWrittenAsTheWordRunTurnAccepts(MemoryParameter memoryType, string word)
    {
        string written = EvaluationJson.Write(Rex() with { MemoryType = memoryType });

        Assert.Contains($"\"memoryType\":\"{word}\"", written);
        Assert.Equal((MemoryParameter?)memoryType, EvaluationJson.Read(written).MemoryType);
        Assert.Equal(word, EvaluationWords.MemoryType(memoryType));
        Assert.Contains(word, eve.Functions.TurnMemoryTypes.All);
    }

    // A field the step's kind does not use is not written, so a kind changed in the editor leaves nothing behind.
    [Theory]
    [InlineData(EvaluationStepKind.Prompt, """{"kind":"prompt","text":"Hi."}""", "a prompt keeps only its text")]
    [InlineData(EvaluationStepKind.NewSession, """{"kind":"newSession"}""", "a marker keeps nothing but its kind")]
    [InlineData(EvaluationStepKind.Purge, """{"kind":"purge"}""", "a purge keeps nothing but its kind")]
    [InlineData(EvaluationStepKind.Wait, """{"kind":"wait","minutes":5}""", "a wait keeps only its minutes")]
    [InlineData(EvaluationStepKind.SwitchChannel, """{"kind":"switchChannel","channel":"telephone"}""", "a switch keeps only its channel")]
    public void AStepKeepsOnlyItsKindsFields(EvaluationStepKind kind, string expected, string equivalenceClass)
    {
        var step = new EvaluationStep
        {
            Kind = kind,
            Text = "Hi.",
            ExpectedAnswer = "left over",
            Scoring = QuestionScoring.Exact,
            Minutes = 5,
            Channel = EvaluationChannel.Telephone
        };
        var evaluation = new Evaluation { Id = "tc", Name = "n", Model = "Sonnet", Steps = [step] };

        string json = EvaluationJson.Write(evaluation);
        string steps = json[(json.IndexOf("\"steps\":[", StringComparison.Ordinal) + "\"steps\":[".Length)..^2];

        Assert.True(steps == expected, $"{equivalenceClass}: {steps}");
    }

    // ---- the rules that stop a save -------------------------------------------------------------------

    // An evaluation that breaks a rule says which rule, so the editor can point at the step to fix.
    [Theory]
    [InlineData("no steps", "The evaluation has no steps, so there is nothing to play.")]
    [InlineData("first step a probe", "The first step after any purge must be a prompt or a new conversation, because nothing said yet means there is nothing to test.")]
    [InlineData("a purge then a probe", "The first step after any purge must be a prompt or a new conversation, because nothing said yet means there is nothing to test.")]
    [InlineData("probe without expected answer", "Step 5 is a question with no expected answer, so it cannot be scored.")]
    [InlineData("contains with no terms", "Step 5 is scored by contains but names no terms the answer must contain.")]
    [InlineData("rubric with no rubric", "Step 5 is scored by rubric but has no rubric.")]
    [InlineData("follow-up with no tries", "Step 5 has a follow-up, so it needs 1 or more tries.")]
    [InlineData("wait of zero minutes", "Step 4 waits, so it needs more than 0 minutes.")]
    [InlineData("prompt with no text", "Step 1 is a prompt with no text.")]
    [InlineData("switch with no channel", "Step 6 switches channel but names no channel.")]
    [InlineData("no name", "The evaluation needs a name.")]
    [InlineData("a model the catalog does not have", "\"Opus 9\" is not a model family in the catalog.")]
    [InlineData("a judge the catalog does not have", "The judge \"Opus 9\" is not a model family in the catalog.")]
    [InlineData("zero passes", "Passes must be 1 or more.")]
    [InlineData("a zero cost cap", "The cost cap must be more than $0, or left blank for none.")]
    public void ACaseThatBreaksARuleSaysWhich(string rule, string problem)
    {
        var moose = Rex();
        var steps = moose.Steps.ToList();
        EvaluationStep probe = steps[4];

        var broken = rule switch
        {
            "no steps" => moose with { Steps = [] },
            "first step a probe" => moose with { Steps = [probe, .. steps] },
            "a purge then a probe" => moose with { Steps = [new EvaluationStep { Kind = EvaluationStepKind.Purge }, probe, .. steps] },
            "probe without expected answer" => With(moose, 4, probe with { ExpectedAnswer = " " }),
            "contains with no terms" => With(moose, 4, probe with { MustContain = [] }),
            "rubric with no rubric" => With(moose, 4, probe with { Scoring = QuestionScoring.Rubric }),
            "follow-up with no tries" => With(moose, 4, probe with { FollowUpMaxTries = 0 }),
            "wait of zero minutes" => With(moose, 3, steps[3] with { Minutes = 0 }),
            "prompt with no text" => With(moose, 0, steps[0] with { Text = "" }),
            "switch with no channel" => moose with { Steps = [.. steps, new EvaluationStep { Kind = EvaluationStepKind.SwitchChannel }] },
            "no name" => moose with { Name = "  " },
            "a model the catalog does not have" => moose with { Model = "Opus 9" },
            "a judge the catalog does not have" => moose with { JudgeModel = "Opus 9" },
            "zero passes" => moose with { Runs = 0 },
            "a zero cost cap" => moose with { CostCapUsd = 0m },
            _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "No such rule row.")
        };

        Assert.Contains(problem, EvaluationValidation.Problems(broken, Families));
    }

    // A control evaluation may question for a fact: what makes it a control is that memory cannot hold the answer, so the category never constrains the steps.
    [Theory]
    [InlineData("the quoted case as it stands")]
    [InlineData("a control case whose probe expects a fact")]
    [InlineData("a case that opens on a new conversation")]
    [InlineData("a case with no caps and no source")]
    public void ACaseThatKeepsEveryRuleHasNoProblems(string equivalenceClass)
    {
        var moose = Rex();
        var evaluation = equivalenceClass switch
        {
            "a control case whose probe expects a fact" => moose with { Category = EvaluationCategory.Control },
            "a case that opens on a new conversation" => moose with { Steps = [new EvaluationStep { Kind = EvaluationStepKind.NewConversation }, .. moose.Steps] },
            "a case with no caps and no source" => moose with { CostCapUsd = null, TimeCapMinutes = null, Source = null },
            _ => moose
        };

        var problems = EvaluationValidation.Problems(evaluation, Families);

        Assert.True(problems.Count == 0, $"{equivalenceClass}: {string.Join(" ", problems)}");
    }

    private static Evaluation With(Evaluation evaluation, int index, EvaluationStep step)
    {
        var steps = evaluation.Steps.ToArray();
        steps[index] = step;
        return evaluation with { Steps = steps };
    }

    // ---- Raw JSON --------------------------------------------------------------------------------------

    // Raw JSON shows the editor's evaluation without the table's version and save stamp, and Apply reads that text back to the same evaluation.
    [Theory]
    [InlineData("a saved case shows without its version and save stamp")]
    [InlineData("an unsaved case with no optionals shows only what it holds")]
    public void RawJsonShowsTheCaseAndAppliesBackUnchanged(string equivalenceClass)
    {
        var evaluation = equivalenceClass switch
        {
            "a saved case shows without its version and save stamp" => Rex(),
            "an unsaved case with no optionals shows only what it holds" => new Evaluation { Id = "tc-bare", Name = "Bare", Model = "Haiku", Steps = [new EvaluationStep { Kind = EvaluationStepKind.Prompt, Text = "Hello." }] },
            _ => throw new ArgumentOutOfRangeException(nameof(equivalenceClass), equivalenceClass, "No such Raw JSON row.")
        };

        string shown = EvaluationJson.WriteEditable(evaluation);
        using var document = System.Text.Json.JsonDocument.Parse(shown);
        var names = document.RootElement.EnumerateObject().Select(property => property.Name).ToArray();
        var applied = EvaluationJson.ReadPasted(shown);

        Assert.True(!names.Contains("version") && !names.Contains("savedAt") && !names.Contains("savedBy"), $"{equivalenceClass}: {string.Join(", ", names)}");
        Assert.True(names[0] == "id" && shown.Contains('\n'), $"{equivalenceClass}: the id leads and the text is indented");
        Assert.True(applied.Problem is null, $"{equivalenceClass}: {applied.Problem}");
        Assert.Equal(EvaluationJson.Write(evaluation with { Version = 0, SavedAt = default, SavedBy = "" }), EvaluationJson.Write(applied.Evaluation!));
    }

    // ---- Raw JSON's Apply ------------------------------------------------------------------------------

    // A pasted evaluation loads unsaved: the table sets version, savedAt and savedBy on Save, and an evaluation with no id gets one as New gives it.
    [Theory]
    [InlineData("a valid case loads as written")]
    [InlineData("a case with no id gets a new one")]
    [InlineData("a blank id gets a new one")]
    [InlineData("pasted version and saved fields are ignored, even unreadable ones")]
    public void APastedCaseLoadsUnsaved(string equivalenceClass)
    {
        var moose = Rex();
        string json = equivalenceClass switch
        {
            "a valid case loads as written" => EvaluationJson.Write(moose, indented: true),
            "a case with no id gets a new one" => """{"name":"No id","model":"Sonnet","steps":[{"kind":"prompt","text":"Hi."}]}""",
            "a blank id gets a new one" => """{"id":"  ","name":"Blank id","model":"Sonnet","steps":[{"kind":"prompt","text":"Hi."}]}""",
            "pasted version and saved fields are ignored, even unreadable ones" => """{"id":"tc-moose","version":"seven","savedAt":"yesterday","savedBy":42,"name":"N","model":"Sonnet","steps":[{"kind":"prompt","text":"Hi."}]}""",
            _ => throw new ArgumentOutOfRangeException(nameof(equivalenceClass), equivalenceClass, "No such paste row.")
        };

        var pasted = EvaluationJson.ReadPasted(json);

        Assert.True(pasted.Problem is null, $"{equivalenceClass}: {pasted.Problem}");
        var evaluation = Assert.IsType<Evaluation>(pasted.Evaluation);
        Assert.True(evaluation.Version == 0 && evaluation.SavedAt == default && evaluation.SavedBy.Length == 0, equivalenceClass);

        switch (equivalenceClass)
        {
            case "a valid case loads as written":
                Assert.Equal(EvaluationJson.Write(moose with { Version = 0, SavedAt = default, SavedBy = "" }), EvaluationJson.Write(evaluation));
                break;
            case "a case with no id gets a new one" or "a blank id gets a new one":
                Assert.Matches("^tc-[0-9a-f]{8}$", evaluation.Id);
                break;
            default:
                Assert.Equal("tc-moose", evaluation.Id);
                break;
        }
    }

    // A paste that is not an evaluation says what is wrong in a sentence, naming the value or field, so it can be fixed in the dialog.
    [Theory]
    [InlineData("malformed JSON names the problem and where", """{"id":"tc-x","name":""", "The text is not valid JSON (line 1, position ")]
    [InlineData("an unknown step kind names it", """{"id":"tc-x","steps":[{"kind":"prompt","text":"Hi."},{"kind":"dance"}]}""", "Step 2 has kind \"dance\", which is not one of: prompt, question, newConversation, newSession, wait, waitUntilRecorded, switchChannel, purge.")]
    [InlineData("a step with no kind says so", """{"steps":[{"text":"Hi."}]}""", "Step 1 has no kind.")]
    [InlineData("a field of the wrong type names the step and field", """{"steps":[{"kind":"wait","minutes":"ten"}]}""", "The value of step 1's minutes is not the kind of value that field holds.")]
    [InlineData("a list is not a case", "[]", "The text is a JSON list, not an evaluation; an evaluation is one object in braces.")]
    [InlineData("an empty box", "  ", "There is no evaluation to apply: the box is empty.")]
    public void APasteThatIsNotACaseNamesTheProblem(string equivalenceClass, string json, string problemStart)
    {
        var pasted = EvaluationJson.ReadPasted(json);

        Assert.True(pasted.Evaluation is null, equivalenceClass);
        Assert.True(pasted.Problem is not null && pasted.Problem.StartsWith(problemStart, StringComparison.Ordinal), $"{equivalenceClass}: {pasted.Problem}");
    }

    // ---- the Evaluations table ----------------------------------------------------------------------------

    // The list reads one row per Id, the one with the highest Version, so an older save never shows as the evaluation,
    // leaves out one whose latest version deletes it, and puts the newest created first by its first version's save, so editing one never moves it.
    [Fact]
    public void TheLatestQueryTakesTheHighestVersionOfEachIdNewestCreatedFirst()
        => Assert.Equal(
            "Evaluations | summarize arg_max(Version, *), CreatedAt = min(SavedAt) by Id | where isnull(Evaluation.deletedAt) | order by CreatedAt desc, Id asc | project Id, Version, SavedAt, SavedBy, Name, Category, Evaluation = tostring(Evaluation), CreatedAt",
            EvaluationTable.LatestQuery);

    // An evaluation's history reads every version of its id, newest first.
    [Fact]
    public void TheHistoryQueryReadsEveryVersionOfOneIdNewestFirst()
        => Assert.Equal(
            "Evaluations | where Id == \"tc-moose\" | order by Version desc | project Id, Version, SavedAt, SavedBy, Name, Category, Evaluation = tostring(Evaluation)",
            EvaluationTable.HistoryQuery("tc-moose"));

    // The next version counts from the highest saved, so two saves never share a version.
    [Theory]
    [InlineData("""[[3]]""", 3, "a case saved three times")]
    [InlineData("""[[null]]""", 0, "an id with no rows, whose max is null")]
    [InlineData("""[]""", 0, "no row at all")]
    public void TheNextVersionCountsFromTheHighestSaved(string rows, int highest, string equivalenceClass)
        => Assert.True(
            EvaluationTable.ReadHighestVersion(KustoTable.Read($$"""{"Tables":[{"TableKind":"PrimaryResult","Columns":[{"ColumnName":"Version"}],"Rows":{{rows}}}]}""")) == highest,
            equivalenceClass);

    // The row carries the evaluation's whole JSON as the Evaluation column, beside the columns a query filters on without reading it.
    [Fact]
    public void TheAppendCommandCarriesTheJson()
    {
        string command = EvaluationTable.AppendCommand(Rex());

        Assert.StartsWith(".set-or-append Evaluations <|\ndatatable(Id: string, Version: int, SavedAt: datetime, SavedBy: string, Name: string, Category: string, EvaluationSnapshotJson: string)", command.ReplaceLineEndings("\n"));
        Assert.Contains("\"tc-moose\", int(1), datetime(2026-10-20T22:16:00.0000000Z), \"Alex\", \"Dog's name across a session break\", \"separateConversation\", ", command);
        Assert.Contains(KustoText.Quote(EvaluationJson.Write(Rex())), command);
        Assert.EndsWith("| project Id, Version, SavedAt, SavedBy, Name, Category, Evaluation = parse_json(EvaluationSnapshotJson)", command);
    }

    // A row whose Evaluation does not read is named with its version rather than dropped, so a broken save is not mistaken for none.
    [Fact]
    public void AnUnreadableRowIsNamedNotDropped()
    {
        string good = System.Text.Json.JsonSerializer.Serialize(EvaluationJson.Write(Rex()));
        string body = $$"""{"Tables":[{"TableKind":"PrimaryResult","Columns":[{"ColumnName":"Id"},{"ColumnName":"Version"},{"ColumnName":"Evaluation"}],"Rows":[["tc-moose",1,{{good}}],["tc-bad",2,"not json"]]}]}""";

        var (cases, unreadable) = EvaluationTable.Read(KustoTable.Read(body));

        Assert.Equal("tc-moose", Assert.Single(cases).Id);
        Assert.StartsWith("tc-bad version 2: ", Assert.Single(unreadable));
    }

    // ---- a fixture ---------------------------------------------------------------------------------------

    private static readonly DateTimeOffset InsertedAt = new(2026, 10, 21, 15, 0, 0, TimeSpan.Zero);

    // The dog's name evaluation, told once and asked again in a new session, as it reads with no version or save stamp.
    private static Evaluation Dog() => new()
    {
        Id = "tc-dog-name-session-break",
        Name = "Dog's name across a session break",
        Description = "Told once, asked again in a new session.",
        Category = EvaluationCategory.SeparateConversation,
        Model = "Sonnet",
        Runs = 1,
        Source = "Alex",
        Steps =
        [
            new EvaluationStep { Kind = EvaluationStepKind.Purge },
            new EvaluationStep { Kind = EvaluationStepKind.Prompt, Text = "My dog's name is Rex." },
            new EvaluationStep { Kind = EvaluationStepKind.WaitUntilRecorded },
            new EvaluationStep { Kind = EvaluationStepKind.NewSession },
            new EvaluationStep { Kind = EvaluationStepKind.Question, Text = "What's my dog's name?", ExpectedAnswer = "Rex", Scoring = QuestionScoring.Contains, MustContain = ["Rex"] }
        ]
    };

    // ---- the drill-down: Evaluation, Trials, Questions, Sessions, Conversations, Turns ----

    private static EvaluationStep Said(EvaluationStepKind kind, string? text = null) => new() { Kind = kind, Text = text, ExpectedAnswer = kind == EvaluationStepKind.Question ? "Rex" : null };

    // The dog's name sample: purge, a prompt, a wait, a new session, the question; each memory parameter is a trial asking the same question.
    [Fact]
    public void AnEvaluationNestsTrialsQuestionsSessionsConversationsAndTurns()
    {
        var evaluation = new Evaluation
        {
            Id = "tc-dog",
            Name = "Dog's name across a session break",
            Model = "Sonnet",
            Steps = [Said(EvaluationStepKind.Purge), Said(EvaluationStepKind.Prompt, "My dog's name is Rex."), Said(EvaluationStepKind.WaitUntilRecorded),
                     Said(EvaluationStepKind.NewSession), Said(EvaluationStepKind.Question, "What's my dog's name?")]
        };

        var root = EvaluationStructure.Build(evaluation, TrialRequests.MemoryParameters);

        Assert.Equal(("Dog's name across a session break", "2 trials · 1 question each"), (root.Heading, root.Detail));
        Assert.Equal(new[] { "Memory: Ephemeral · Thread: Unthreaded · Model: Sonnet · Questions: 1 question written in the evaluation", "Memory: Persistent · Thread: Unthreaded · Model: Sonnet · Questions: 1 question written in the evaluation" },
            root.Children.Select(trial => trial.Detail));
        var question = Assert.Single(root.Children[1].Children);
        Assert.Equal(("What's my dog's name? · Expected Answer: Rex", "2 sessions"), (question.Detail, question.About));
        Assert.Equal(new[] { "Prompt: My dog's name is Rex.", "Prompt (the question): What's my dog's name?" },
            question.Children.Select(session => Assert.Single(Assert.Single(session.Children).Children).Detail));
    }

    // A benchmark evaluation's trials name the benchmark, its flavor, how many questions and which revision, on their own line.
    [Fact]
    public void ABenchmarkTrialNamesWhereItsQuestionsComeFrom()
    {
        var evaluation = new Evaluation
        {
            Id = "tc-lme",
            Model = "Sonnet",
            Category = EvaluationCategory.Benchmark,
            Benchmark = new EvaluationBenchmark { Name = "LongMemEval", Flavor = "oracle", Revision = "98d7416c24c778c2fee6e6f3006e7a073259d48f", QuestionIds = ["q1", "q2"] }
        };

        var trial = EvaluationStructure.Build(evaluation, TrialRequests.MemoryParameters).Children[0];

        Assert.Equal("Memory: Ephemeral · Thread: Unthreaded · Model: Sonnet · Questions: LongMemEval oracle, 2 questions, revision 98d7416", trial.Detail);
    }

    // A pass's line reads the run's own snapshot, so a run that left a contested question out counts the questions it played.
    [Fact]
    public void APassCountsTheQuestionsItsRunPlayed()
    {
        var snapshot = new Evaluation
        {
            Id = "tc-lme",
            Model = "Sonnet",
            Category = EvaluationCategory.Benchmark,
            Benchmark = new EvaluationBenchmark { Name = "LongMemEval", Flavor = "oracle", Revision = "98d7416c24c778c2fee6e6f3006e7a073259d48f", QuestionIds = ["q1", "q2", "q4", "q5"] }
        };

        Assert.Equal("Thread: Unthreaded · Model: Sonnet · Questions: LongMemEval oracle, 4 questions, revision 98d7416", EvaluationStructure.HowPlayed(snapshot, writtenQuestions: 5));
    }

    // A run with its own recall settings says so on its pass line; one using Enrich Settings says nothing more.
    [Fact]
    public void APassNamesTheRecallItsRunPlayedWith()
    {
        var evaluation = new Evaluation { Id = "tc-r", Model = "Sonnet", RecallSimilarity = 0.25 };

        Assert.Equal("Thread: Unthreaded · Model: Sonnet · Questions: 0 questions written in the evaluation · Recall: Similarity 0.25, the rest from Enrich Settings",
            EvaluationStructure.HowPlayed(evaluation, writtenQuestions: 0));
    }

    // A run's similarity override is blank or between 0 and 1, so a typo cannot run a trial at an impossible setting.
    [Theory]
    [InlineData("blank uses Enrich Settings", "", true, null)]
    [InlineData("a number in range", "0.25", true, 0.25)]
    [InlineData("above one", "1.5", false, null)]
    [InlineData("not a number", "low", false, null)]
    public void ARunsSimilarityIsBlankOrInRange(string equivalenceClass, string typed, bool accepted, double? expected)
    {
        _ = equivalenceClass;
        string? problem = RecallOverrides.ReadSimilarity(typed, out double? similarity);
        Assert.Equal(accepted, problem is null);
        Assert.Equal(expected, similarity);
    }

    // A run's Packed Turns override is blank or a whole number in range.
    [Theory]
    [InlineData("blank uses Enrich Settings", "", true, null)]
    [InlineData("a whole number in range", "8", true, 8)]
    [InlineData("zero packs nothing, so it is refused", "0", false, null)]
    [InlineData("a fraction", "2.5", false, null)]
    public void ARunsPackedTurnsIsBlankOrAWholeNumberInRange(string equivalenceClass, string typed, bool accepted, int? expected)
    {
        _ = equivalenceClass;
        string? problem = RecallOverrides.ReadPackedTurns(typed, out int? packed);
        Assert.Equal(accepted, problem is null);
        Assert.Equal(expected, packed);
    }

    // A run's Eve weight override is blank or in range.
    [Theory]
    [InlineData("blank uses Enrich Settings", "", true, null)]
    [InlineData("a number in range", "0.25", true, 0.25)]
    [InlineData("above one, which would outrank the user", "1.5", false, null)]
    public void ARunsEveWeightIsBlankOrInRange(string equivalenceClass, string typed, bool accepted, double? expected)
    {
        _ = equivalenceClass;
        string? problem = RecallOverrides.ReadEveWeight(typed, out double? weight);
        Assert.Equal(accepted, problem is null);
        Assert.Equal(expected, weight);
    }

    // A run's Turns Before override is blank or a whole number in range.
    [Theory]
    [InlineData("blank uses Enrich Settings", "", true, null)]
    [InlineData("zero packs a turn alone", "0", true, 0)]
    [InlineData("past the most", "6", false, null)]
    public void ARunsTurnsBeforeIsBlankOrAWholeNumberInRange(string equivalenceClass, string typed, bool accepted, int? expected)
    {
        _ = equivalenceClass;
        string? problem = RecallOverrides.ReadTurnsBefore(typed, out int? before);
        Assert.Equal(accepted, problem is null);
        Assert.Equal(expected, before);
    }

    // The settings are kept in the evaluation's JSON only when named, so an evaluation saved before them keeps its exact JSON.
    [Fact]
    public void ARunsRecallSettingsSurviveTheEvaluationsJsonAndAbsentOnesAreNotWritten()
    {
        var named = EvaluationJson.Read(EvaluationJson.Write(new Evaluation { Id = "tc-r", Model = "Sonnet", RecallSimilarity = 0.25, RecallPackedTurns = 8 }));

        Assert.Equal((0.25, 8), (named.RecallSimilarity, named.RecallPackedTurns));
        Assert.DoesNotContain("recall", EvaluationJson.Write(new Evaluation { Id = "tc-r", Model = "Sonnet" }), StringComparison.OrdinalIgnoreCase);
    }

    // Sessions and conversations break where the evaluation's steps say, so a question's history has the shape it was written with.
    [Theory]
    [InlineData("a new conversation splits a session", "prompt,newConversation,question", "1:1")]
    [InlineData("a boundary before anything is said draws no empty session", "newSession,purge,prompt,newSession,question", "1,1")]
    [InlineData("steps that say nothing draw no turn", "prompt,wait,switchChannel,question", "2")]
    public void SessionsAndConversationsFollowTheBoundaries(string equivalenceClass, string kinds, string expected)
    {
        var steps = kinds.Split(',').Select(kind => Said(Enum.Parse<EvaluationStepKind>(kind, ignoreCase: true), kind)).ToArray();

        var question = Assert.Single(EvaluationStructure.BuildQuestions(steps));

        // Sessions by comma, conversations by colon, each the number of turns it holds.
        string shape = string.Join(",", question.Children.Select(session => string.Join(":", session.Children.Select(conversation => conversation.Children.Count))));
        Assert.True(expected == shape, $"{equivalenceClass}: {shape}");
    }

    // ---- an evaluation made from LongMemEval ----

    private static LongMemEvalQuestion Drawn(string id, string type = "single-session-user") => new(
        "oracle", id, type, false, $"What about {id}?", $"answer {id}", "2023/05/30 (Tue) 10:00",
        ["s1", "s2"], ["2023/05/20 (Sat) 09:00", "2023/05/25 (Thu) 18:00"], [$"{id}-k1", $"{id}-k2"], ["s2"], 4);

    // Five drawn questions become one evaluation that names them by id and carries no steps, and it can be saved as it is.
    [Fact]
    public void DrawnLongMemEvalQuestionsMakeOneEvaluationThatNamesThemById()
    {
        var drawn = new[] { Drawn("q1"), Drawn("q2", "temporal-reasoning"), Drawn("q3"), Drawn("q4"), Drawn("q5") };

        var evaluation = LongMemEvalEvaluation.From(LongMemEvalPublication.Flavors[0], drawn, "98d7416c24c7", "tc-lme", "Sonnet", "Alex", InsertedAt)!;

        Assert.Equal(("LongMemEval Oracle: 5 random questions", EvaluationCategory.Benchmark, 0), (evaluation.Name, evaluation.Category, evaluation.Steps.Count));
        Assert.Equal(new[] { "q1", "q2", "q3", "q4", "q5" }, evaluation.Benchmark!.QuestionIds);
        Assert.Equal(("oracle", "98d7416c24c7"), (evaluation.Benchmark.Flavor, evaluation.Benchmark.Revision));
        Assert.Equal(1, evaluation.Runs);
        Assert.Equal(new[] { MemoryParameter.Persistent }, evaluation.PlayedTrials);
        Assert.Empty(EvaluationValidation.Problems(evaluation, Families));
        Assert.Equal(EvaluationJson.Content(evaluation), EvaluationJson.Content(EvaluationJson.Read(EvaluationJson.Write(evaluation))));
    }

    // A set not yet imported gives no questions, which makes no evaluation rather than an empty one.
    [Fact]
    public void NoDrawnQuestionsMakeNoEvaluation()
        => Assert.Null(LongMemEvalEvaluation.From(LongMemEvalPublication.Flavors[0], [], string.Empty, "tc-lme", "Sonnet", "Alex", InsertedAt));

    // A benchmark evaluation asks its benchmark's questions and carries no steps of its own, so it plays what the benchmark published.
    [Theory]
    [InlineData("a benchmark with no question ids", 0, false, "The evaluation names a benchmark but no questions from it.")]
    [InlineData("a benchmark with steps as well", 1, true, "The evaluation names benchmark questions and steps; it asks one or the other.")]
    public void ABenchmarkEvaluationAsksItsQuestionsAndNotSteps(string equivalenceClass, int questionIds, bool withSteps, string problem)
    {
        var evaluation = LongMemEvalEvaluation.From(LongMemEvalPublication.Flavors[0], [Drawn("q1")], "r", "tc-lme", "Sonnet", "Alex", InsertedAt)! with
        {
            Benchmark = new EvaluationBenchmark { Name = "LongMemEval", Flavor = "oracle", Revision = "r", QuestionIds = Enumerable.Repeat("q1", questionIds).ToArray() },
            Steps = withSteps ? [new EvaluationStep { Kind = EvaluationStepKind.Prompt, Text = "Hi." }] : []
        };

        Assert.True(EvaluationValidation.Problems(evaluation, Families).Contains(problem), equivalenceClass);
    }

    // Each history session is dated as the benchmark dates it and holds the benchmark's own turns; the question is its own last session,
    // on its question date; an id the loaded set does not hold says so rather than vanishing.
    [Fact]
    public void ALongMemEvalQuestionNestsItsDatedHistoryThenTheQuestion()
    {
        var turns = new Dictionary<string, IReadOnlyList<LongMemEvalTurn>>
        {
            ["q1-k1"] = [new LongMemEvalTurn(0, "user", "I adopted a dog.", false), new LongMemEvalTurn(1, "assistant", "Congratulations!", false)],
            ["q1-k2"] = [new LongMemEvalTurn(0, "user", "His name is Rex.", true)]
        };

        var questions = EvaluationStructure.BenchmarkQuestions(["q1", "gone"], [Drawn("q1")], turns);

        Assert.Equal(new[] { "2023/05/20 (Sat) 09:00 · loaded into memory", "2023/05/25 (Thu) 18:00 · loaded into memory", "2023/05/30 (Tue) 10:00 · asked" },
            questions[0].Children.Select(session => session.Detail));
        Assert.Equal(new[] { "User: I adopted a dog.", "Assistant: Congratulations!" },
            Assert.Single(questions[0].Children[0].Children).Children.Select(turn => turn.Detail));
        Assert.Equal("gone · not loaded; import its set on Data, Benchmarks", questions[1].Detail);
    }

    // A benchmark evaluation is played as four steps per question, built from its ids: load the history, wait until it is recorded, ask, judge.
    [Fact]
    public void ABenchmarkEvaluationIsPlayedAsLoadWaitAskAndJudgePerQuestion()
    {
        var evaluation = LongMemEvalEvaluation.From(LongMemEvalPublication.Flavors[0], [Drawn("q1"), Drawn("q2")], "r", "tc-lme", "Sonnet", "Alex", InsertedAt)!;

        var steps = PlayedSteps.Of(evaluation);

        Assert.Equal(new[]
        {
            (EvaluationStepKind.LoadHistory, "q1"), (EvaluationStepKind.WaitUntilRecorded, "q1"), (EvaluationStepKind.Question, "q1"), (EvaluationStepKind.Judge, "q1"),
            (EvaluationStepKind.LoadHistory, "q2"), (EvaluationStepKind.WaitUntilRecorded, "q2"), (EvaluationStepKind.Question, "q2"), (EvaluationStepKind.Judge, "q2")
        }, steps.Select(step => (step.Kind, step.QuestionId!)));
        Assert.Equal(2, PlayedSteps.QuestionCount(evaluation));
        Assert.Empty(evaluation.Steps);
    }

    // A pause plays as a Wait of that many seconds after each question's Wait until recorded and before it is asked; none plays no Wait.
    [Theory]
    [InlineData(5, true)] // a pause
    [InlineData(0, false)] // zero, as no pause
    public void APauseWaitsBeforeEachQuestion(int seconds, bool waits)
    {
        var drawn = LongMemEvalEvaluation.From(LongMemEvalPublication.Flavors[0], [Drawn("q1")], "r", "tc-lme", "Sonnet", "Alex", InsertedAt)!;
        var evaluation = drawn with { Benchmark = drawn.Benchmark! with { PauseSeconds = seconds } };

        var steps = PlayedSteps.Of(evaluation);

        Assert.Equal(waits
            ? new[] { EvaluationStepKind.LoadHistory, EvaluationStepKind.WaitUntilRecorded, EvaluationStepKind.Wait, EvaluationStepKind.Question, EvaluationStepKind.Judge }
            : new[] { EvaluationStepKind.LoadHistory, EvaluationStepKind.WaitUntilRecorded, EvaluationStepKind.Question, EvaluationStepKind.Judge }, steps.Select(step => step.Kind));
        if (waits)
            Assert.Equal(TimeSpan.FromSeconds(seconds), steps[2].WaitFor);
    }

    // LongMemEval writes its dates in its own format with no zone; they are read as UTC, and anything else is refused rather than guessed.
    [Theory]
    [InlineData("2023/05/20 (Sat) 02:21", "2023-05-20T02:21:00+00:00", "the benchmark's own format")]
    [InlineData("2023/05/20", "2023-05-20T00:00:00+00:00", "a date with no time is midnight")]
    [InlineData("May 20, 2023", null, "a date in another format")]
    [InlineData("", null, "no date at all")]
    public void ALongMemEvalDateIsReadInTheBenchmarksFormat(string text, string? expected, string equivalenceClass)
    {
        var parsed = LongMemEvalHistory.ParseDate(text);
        Assert.True(parsed?.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture) == expected, $"{equivalenceClass}: {parsed}");
        if (parsed is { } moment)
            Assert.Equal(text.Length > 12 ? text : text + " (Sat) 00:00", LongMemEvalHistory.FormatDate(moment));
    }

    // A user turn opens an exchange and the reply after it is its response; a turn with no partner keeps the other side empty.
    [Theory]
    [InlineData("user,assistant,user,assistant", "u0>a1|u2>a3", "turns that alternate")]
    [InlineData("user,user,assistant", "u0>|u1>a2", "two user turns in a row")]
    [InlineData("assistant,user", ">a0|u1>", "a session the assistant opens")]
    public void ALongMemEvalSessionIsPairedIntoExchanges(string roles, string expected, string equivalenceClass)
    {
        var turns = roles.Split(',').Select((role, index) => new LongMemEvalTurn(index, role, $"{role[0]}{index}", false)).ToArray();
        var question = Drawn("q1") with { SessionIds = ["s1"], SessionDates = ["2023/05/20 (Sat) 09:00"], SessionKeys = ["q1-k1"] };

        var exchanges = LongMemEvalHistory.Exchanges(question, new Dictionary<string, IReadOnlyList<LongMemEvalTurn>> { ["q1-k1"] = turns });

        Assert.True(string.Join("|", exchanges.Select(exchange => $"{exchange.Prompt}>{exchange.Response}")) == expected, equivalenceClass);
        Assert.Equal(Enumerable.Range(0, exchanges.Count).Select(second => new DateTimeOffset(2023, 5, 20, 9, 0, second, TimeSpan.Zero)), exchanges.Select(exchange => exchange.Time));
    }

    // Each question is its own user, so one question's history is never recalled for another; ids are the same each time they are made.
    [Fact]
    public void EachBenchmarkQuestionIsItsOwnUserWithStableIds()
    {
        Assert.NotEqual(LongMemEvalHistory.UserIdFor("tr-1", "q1"), LongMemEvalHistory.UserIdFor("tr-1", "q2"));
        Assert.Equal(LongMemEvalHistory.StableId("tr-1", "q1", "turn", "k1", "1"), LongMemEvalHistory.StableId("tr-1", "q1", "turn", "k1", "1"));
        Assert.NotEqual(LongMemEvalHistory.StableId("tr-1", "q1", "turn", "k1", "1"), LongMemEvalHistory.StableId("tr-1", "q1", "turn", "k1", "2"));
    }

    // Questions are drawn by a random number per row, because Kusto's sample favours speed over an even draw, from one type when one is chosen.
    [Theory]
    [InlineData(null, "Questions | where Flavor == \"oracle\" | where QuestionId !in (contested) | extend Draw = rand() | top 5 by Draw asc")] // every type
    [InlineData("single-session-user", "| where QuestionType == \"single-session-user\" | where QuestionId !in (contested) | extend Draw = rand() | top 5 by Draw asc")] // one type, as calibration asks
    [InlineData(LongMemEvalPublication.AbstentionFilter, "| where IsAbstention | where QuestionId !in (contested) | extend Draw = rand() | top 5 by Draw asc")] // abstention, which is marked on the id rather than the type
    public void LongMemEvalQuestionsAreDrawnByARandomNumberPerRow(string? questionType, string expected)
        => Assert.Contains(expected, LongMemEvalPublication.RandomQuestionsQuery("oracle", 5, questionType), StringComparison.Ordinal);

    // A draw for an evaluation takes only questions staged in StagedBenchmarkTurns, before the random pick, so it returns ready questions up to the count.
    [Fact]
    public void ADrawForAnEvaluationTakesOnlyReadyQuestions()
        => Assert.Contains("Questions | where Flavor == \"oracle\" | where QuestionId in (StagedBenchmarkTurns | where Flavor == \"oracle\" | distinct QuestionId) | where QuestionId !in (contested) | extend Draw = rand()",
            LongMemEvalPublication.RandomQuestionsQuery("oracle", 5, readyOnly: true), StringComparison.Ordinal);

    // Fewer ready than asked says how many and that it asks those, since the evaluation runs what is ready rather than waiting.
    [Fact]
    public void FewerReadyThanAskedSaysSo()
        => Assert.Equal("30 of 50 questions were ready, so it asks those 30.", LongMemEvalSizes.FewerReady(30, 50));

    // A random draw leaves out what is contested for LongMemEval as its latest row says, before the draw, and reads nothing contested while the table is missing.
    [Fact]
    public void ARandomDrawLeavesOutContestedQuestions()
    {
        string query = LongMemEvalPublication.RandomQuestionsQuery("oracle", 1);

        Assert.StartsWith("let contested = " + ContestedQuestionsTable.ContestedIdsQuery() + ";", query, StringComparison.Ordinal);
        Assert.Contains("union isfuzzy=true ContestedQuestions, (datatable(", ContestedQuestionsTable.ContestedIdsQuery("LongMemEval"), StringComparison.Ordinal);
        Assert.Contains("| where Source == \"LongMemEval\" | summarize arg_max(ContestedAt, Contested) by Source, QuestionId | where Contested", ContestedQuestionsTable.ContestedIdsQuery("LongMemEval"), StringComparison.Ordinal);
    }

    // A question's standing is its latest row, whichever order the rows arrive in.
    [Fact]
    public void AQuestionsStandingIsItsLatestContestRow()
    {
        var rows = KustoTable.Read("""
            [{"TableKind":"PrimaryResult",
              "Columns":[{"ColumnName":"Source"},{"ColumnName":"QuestionId"},{"ColumnName":"Contested"},{"ColumnName":"ContestedBy"},{"ColumnName":"ContestedBecause"},{"ColumnName":"Reference"},{"ColumnName":"ContestedAt"}],
              "Rows":[
                ["LoCoMo","conv-47_q148",false,"Alex","asked on purpose","Maharana","2026-11-18T00:00:00Z"],
                ["LoCoMo","conv-47_q148",true,"Alex","practice what","Maharana","2026-11-17T00:00:00Z"],
                ["LongMemEval","gpt4_e414231f",true,"Alex and eve","deciding to upgrade is not fixing","Wu","2026-11-12T00:00:00Z"]
              ]}]
            """);

        var standings = ContestedQuestionsTable.ReadStandings(rows);

        Assert.False(standings["conv-47_q148"].Contested);
        Assert.Equal("asked on purpose", standings["conv-47_q148"].Because);
        Assert.True(standings["gpt4_e414231f"].Contested);
    }

    // What the Questions page says of a question's contest.
    [Theory]
    [InlineData(null, "Not contested.")] // never contested
    [InlineData(true, "Contested by Alex on 2026-11-17: practice what")] // contested, by whom, when and why
    [InlineData(false, "Contest withdrawn by Alex on 2026-11-17: practice what")] // a withdrawal says so
    public void AContestsStandingReadsAsOneLine(bool? contested, string expected)
    {
        var standing = contested is { } value
            ? new ContestStanding("LoCoMo", "conv-47_q148", value, "Alex", "practice what", "Maharana", DateTimeOffset.Parse("2026-11-17T20:00:00Z", System.Globalization.CultureInfo.InvariantCulture))
            : null;
        Assert.Equal(expected, ContestedQuestionsTable.StandingLine(standing));
    }

    // A contest is written only with its reason.
    [Theory]
    [InlineData(true, "  ", "Say why the expected answer is wrong, then Contest.")] // contesting with no reason
    [InlineData(false, null, "Say why the contest is withdrawn, then Withdraw.")] // withdrawing with no reason
    [InlineData(true, "practice what", null)] // a reason given: it can be written
    public void AContestNeedsItsReason(bool contested, string? because, string? expected)
        => Assert.Equal(expected, ContestedQuestionsTable.MissingReason(contested, because));

    // Many contests go in one command, a datatable row each.
    [Fact]
    public void ManyContestsAreAppendedInOneCommand()
    {
        var at = DateTimeOffset.Parse("2026-11-17T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        string command = ContestedQuestionsTable.AppendCommand([
            new ContestStanding("LoCoMo", "conv-47_q003", true, "audit", "HALLUCINATION: no such place", "ref", at),
            new ContestStanding("LoCoMo", "conv-26_q002", true, "audit", "TEMPORAL_ERROR: wrong year", "ref", at)]);

        Assert.StartsWith(".set-or-append ContestedQuestions <|", command, StringComparison.Ordinal);
        Assert.Contains("\"conv-47_q003\", true", command, StringComparison.Ordinal);
        Assert.Contains("\"conv-26_q002\", true", command, StringComparison.Ordinal);
    }

    // The audit counts a conversation's questions from 0 in file order; Eve counts them from 1 under the conversation's sample id.
    [Fact]
    public void LoCoMosAuditNamesEvesQuestionIds()
    {
        var findings = LoCoMoAudit.Read(6, """[{"question_id":"locomo_6_qa2","error_type":"HALLUCINATION","reasoning":"McGee's is never named"}]""");

        Assert.Equal(new LoCoMoAudit.Finding("conv-47_q003", "HALLUCINATION", "McGee's is never named"), Assert.Single(findings));
    }

    // Which audit findings are filed: a citation-only one never, nor one already contested or withdrawn by hand; one the old import withdrew is.
    [Theory]
    [InlineData("HALLUCINATION", null, null, true)] // never contested: filed
    [InlineData("WRONG_CITATION", null, null, false)] // a right answer citing the wrong turn scores nothing wrong
    [InlineData("TEMPORAL_ERROR", true, "practice what", false)] // already contested
    [InlineData("TEMPORAL_ERROR", false, LoCoMoAudit.ImportWithdrawalReason, true)] // withdrawn by the 2026-11-14 import, not by a person
    [InlineData("AMBIGUOUS", false, "Alex read it and it holds", false)] // withdrawn by someone's own hand stands
    public void LoCoMosAuditFilesOnlyWhatIsStillToSetAside(string errorType, bool? contested, string? because, bool filed)
    {
        var standings = new Dictionary<string, ContestStanding>(StringComparer.Ordinal);
        if (contested is { } value)
            standings["conv-47_q003"] = new ContestStanding("LoCoMo", "conv-47_q003", value, "someone", because!, "ref", DateTimeOffset.UnixEpoch);

        var toFile = LoCoMoAudit.ToFile([new LoCoMoAudit.Finding("conv-47_q003", errorType, "why"), new LoCoMoAudit.Finding("conv-47_q003", errorType, "again")], standings);

        Assert.Equal(filed ? 1 : 0, toFile.Count);
    }

    // Questions shows its uncontested and its contested questions as their boxes say, and narrows by a searched word.
    [Theory]
    [InlineData(true, true, null, "q1,q2,q3")] // both checked: everything loaded
    [InlineData(true, false, null, "q1,q3")] // Contested unchecked: the contested one left out, a withdrawn one kept
    [InlineData(false, true, null, "q2")] // Uncontested unchecked: only the contested one
    [InlineData(false, false, null, "")] // neither: nothing
    [InlineData(true, true, "FIFA", "q2")] // a word in the question, case aside
    [InlineData(true, true, "gamepad", "q2")] // a word in the expected answer
    [InlineData(true, false, "gamepad", "")] // the only match is contested and hidden
    [InlineData(true, true, "q3", "q3")] // the id itself
    public void QuestionsShowUncontestedAndContestedAsTheirBoxesSay(bool uncontested, bool contested, string? word, string expected)
    {
        static LongMemEvalQuestion Question(string id, string asked, string answer)
            => new("locomo", id, "open-domain", false, asked, answer, string.Empty, [], [], [], [], 0);
        var questions = new[] { Question("q1", "Where did they meet?", "A park"), Question("q2", "What should James practice before FIFA 23?", "Control with a gamepad"), Question("q3", "Who won?", "John") };
        var standings = new Dictionary<string, ContestStanding>(StringComparer.Ordinal)
        {
            ["q2"] = new("LoCoMo", "q2", true, "Alex", "practice what", "ref", DateTimeOffset.UnixEpoch),
            ["q3"] = new("LoCoMo", "q3", false, "Alex", "withdrawn", "ref", DateTimeOffset.UnixEpoch)
        };

        Assert.Equal(expected, string.Join(",", QuestionList.Shown(questions, standings, uncontested, contested, word).Select(question => question.QuestionId)));
    }

    // The set dropdown holds every set under its benchmark's heading, by its whole title, the ones with nothing imported marked, a one-set benchmark alone.
    [Fact]
    public void TheSetDropdownGroupsEverySetAndMarksTheLoaded()
    {
        var choices = QuestionList.Choices(LongMemEvalPublication.Flavors, new Dictionary<string, int>(StringComparer.Ordinal) { ["s"] = 500, ["locomo"] = 1540 });
        string Line(QuestionList.SetChoice choice) => choice.IsHeading ? $"[{choice.Text}]" : choice.Loaded ? choice.Text : $"~{choice.Text}";

        Assert.Equal("[LongMemEval],~LongMemEval Oracle,LongMemEval S,~LongMemEval M,LoCoMo", string.Join(",", choices.Take(5).Select(Line)));
        Assert.Contains("~PerLTQA", choices.Select(Line));
        Assert.Equal(LongMemEvalPublication.Flavors.Count, choices.Count(choice => !choice.IsHeading));
    }

    // A set partly imported can be chosen and says how far it got; one wholly imported is its name alone, one with none says so.
    [Theory]
    [InlineData(12, 8593, "Conflict Resolution (12 of 8,593 questions imported)", true)] // partly imported, chosen with what is there
    [InlineData(500, 500, "Conflict Resolution", true)] // wholly imported
    [InlineData(0, 8593, "Conflict Resolution (none imported)", false)] // nothing imported, a ghost
    public void ASetPartlyImportedCanBeChosenAndSaysHowFar(int imported, int published, string expected, bool chosen)
    {
        var choice = new QuestionList.SetChoice("Conflict Resolution", "conflict", imported, published);
        Assert.Equal(expected, choice.Label);
        Assert.Equal(chosen, choice.Loaded);
    }

    // The count line above the list, and what it says when fewer are shown.
    [Theory]
    [InlineData(1540, 99, 1540, "1,540 questions · 99 contested · 1,441 in play · showing the first 200 of 1,540; search to narrow")] // more than a page draws
    [InlineData(150, 2, 150, "150 questions · 2 contested · 148 in play")] // every question drawn
    [InlineData(150, 2, 2, "150 questions · 2 contested · 148 in play · showing 2")] // narrowed to a few
    public void QuestionsCountWhatIsLoadedAndShown(int total, int contested, int shown, string expected)
        => Assert.Equal(expected, QuestionList.CountLine(total, contested, shown));

    // An evaluation saved with Include contested draws and plays its contested questions; absent, as every older one is, leaves them out.
    [Theory]
    [InlineData(null, "q1,q3")] // saved before the box, or with it unticked: the contested one left out
    [InlineData(true, "q1,q2,q3")] // Include contested ticked: every question played
    public void IncludeContestedPlaysTheContestedToo(bool? include, string expected)
    {
        var evaluation = new Evaluation { Id = "tc-include", Benchmark = new EvaluationBenchmark { Name = "LoCoMo", Flavor = "locomo", QuestionIds = ["q1", "q2", "q3"], Size = LongMemEvalSize.SmokeTest, IncludeContested = include } };
        var contested = new HashSet<string>(StringComparer.Ordinal) { "q2" };

        Assert.Equal(expected, string.Join(",", ContestedQuestionsTable.WithoutContested(evaluation, contested).Benchmark!.QuestionIds));
        Assert.Equal(include != true, LongMemEvalPublication.RandomQuestionsQuery("locomo", 1, includeContested: include == true).Contains("!in (contested)", StringComparison.Ordinal));
    }

    // Purge withdraws every audit contest still standing, and a later Import files them again; a person's own contest is left alone.
    [Fact]
    public void PurgingTheAuditWithdrawsOnlyItsOwnContestsAndImportRestoresThem()
    {
        var standings = new Dictionary<string, ContestStanding>(StringComparer.Ordinal)
        {
            ["conv-26_q024"] = new("LoCoMo", "conv-26_q024", true, LoCoMoAudit.ContestedBy, "HALLUCINATION: no such book", LoCoMoAudit.Reference, DateTimeOffset.UnixEpoch),
            ["conv-47_q148"] = new("LoCoMo", "conv-47_q148", true, "Alex", "practice what", "ref", DateTimeOffset.UnixEpoch)
        };

        var withdrawals = LoCoMoAudit.Withdrawals(standings, "Alex", DateTimeOffset.UnixEpoch.AddDays(1));

        Assert.Equal("conv-26_q024", Assert.Single(withdrawals).QuestionId);
        Assert.False(withdrawals[0].Contested);
        Assert.Equal(1, LoCoMoAudit.Standing(standings));
        standings["conv-26_q024"] = withdrawals[0];
        Assert.Equal(0, LoCoMoAudit.Standing(standings));
        Assert.Single(LoCoMoAudit.ToFile([new LoCoMoAudit.Finding("conv-26_q024", "HALLUCINATION", "no such book")], standings));
    }

    // A run plays a benchmark evaluation without its contested questions, unless the question was named on purpose.
    [Theory]
    [InlineData(LongMemEvalSize.MegaSmokeTest, "q1,q3")] // a drawn evaluation played again leaves the contested one out
    [InlineData(null, "q1,q3")] // an evaluation saved before sizes were recorded is played the same way
    [InlineData(LongMemEvalSize.NamedQuestion, "q1,q2,q3")] // a question named by its id is asked even when contested
    public void APlayedEvaluationLeavesOutItsContestedQuestions(LongMemEvalSize? size, string expected)
    {
        var evaluation = new Evaluation { Id = "tc-contested", Benchmark = new EvaluationBenchmark { Name = "LongMemEval", Flavor = "oracle", QuestionIds = ["q1", "q2", "q3"], Size = size } };
        var contested = new HashSet<string>(StringComparer.Ordinal) { "q2" };

        Assert.Equal(expected, string.Join(",", ContestedQuestionsTable.WithoutContested(evaluation, contested).Benchmark!.QuestionIds));
    }

    // A drawn evaluation's name says how many and of which type; one question is the default New draws.
    [Fact]
    public void ADrawnEvaluationIsNamedForItsCountAndType()
    {
        var one = LongMemEvalEvaluation.From(LongMemEvalPublication.Flavors[0], [Drawn("q1", "single-session-user")], "r", "tc-lme", "Sonnet", "Alex", InsertedAt, "single-session-user")!;

        Assert.Equal("LongMemEval Oracle: 1 random single-session-user question", one.Name);
        Assert.Equal(1, LongMemEvalEvaluation.DefaultQuestionCount);
    }

    // An evaluation records which trials it plays, in the order a run plays them; one saved before it was asked plays every trial.
    [Theory]
    [InlineData(null, "none,persistent")] // saved before trials were recorded: every trial
    [InlineData(new[] { MemoryParameter.Persistent }, "persistent")] // one trial kept
    [InlineData(new[] { MemoryParameter.Persistent, MemoryParameter.None }, "none,persistent")] // both, named in any order: the run's order
    public void AnEvaluationPlaysTheTrialsItRecords(MemoryParameter[]? trials, string expected)
    {
        var read = EvaluationJson.Read(EvaluationJson.Write(new Evaluation { Id = "tc-trials", Name = "Trials", Model = "Sonnet", Trials = trials }));
        Assert.Equal(expected, string.Join(",", read.PlayedTrials.Select(EvaluationWords.MemoryType)));
    }

    // A delete is a version like any other, so the evaluation's runs keep naming an evaluation that the table still holds.
    [Fact]
    public void ADeletedEvaluationKeepsItsDeletionAndHowItsQuestionsWereDrawn()
    {
        var deletedAt = new DateTimeOffset(2026, 11, 7, 15, 30, 0, TimeSpan.Zero);
        var read = EvaluationJson.Read(EvaluationJson.Write(new Evaluation
        {
            Id = "tc-gone",
            Name = "Gone",
            Model = "Sonnet",
            DeletedAt = deletedAt,
            Benchmark = new EvaluationBenchmark { Name = "LongMemEval", Flavor = "oracle", QuestionIds = ["q1"], Size = LongMemEvalSize.ABTest, QuestionSet = 3, QuestionSetVersion = "v1" }
        }));

        Assert.Equal(deletedAt, read.DeletedAt);
        Assert.Equal((LongMemEvalSize?)LongMemEvalSize.ABTest, read.Benchmark!.Size);
        Assert.Equal(3, read.Benchmark.QuestionSet);
        Assert.Equal("v1", read.Benchmark.QuestionSetVersion);
    }

    // A drawn evaluation is named for its source, size and the hour it was drawn, Central; an A/B Test adds its question set, and no name lists its questions.
    [Theory]
    [InlineData(LongMemEvalSize.SmokeTest, 3, "LongMemEval Oracle Smoke Test 2026-11-07 0900")] // the set is ignored off an A/B Test
    [InlineData(LongMemEvalSize.ABTest, 3, "LongMemEval Oracle AB Test Set 3 v1 2026-11-07 0900")] // the question set and its version
    [InlineData(LongMemEvalSize.Full, 3, "LongMemEval Oracle Full 2026-11-07 0900")] // every question
    [InlineData(LongMemEvalSize.MegaSmokeTest, 3, "LongMemEval Oracle Mega Smoke Test 2026-11-07 0900")] // five random questions, no set
    [InlineData(LongMemEvalSize.NamedQuestion, 3, "LongMemEval Oracle Named Question q1 2026-11-07 0900")] // one question named by its id, which the name carries
    public void ADrawnEvaluationIsNamedForItsSourceSizeAndHour(LongMemEvalSize size, int set, string expected)
    {
        DisplayClock.TimeZone = DisplayTimeZoneSettings.DefaultZone;
        var drawnAt = new DateTimeOffset(2026, 11, 7, 15, 30, 0, TimeSpan.Zero);
        var named = LongMemEvalSizes.Named(
            new Evaluation { Id = "tc-drawn", Benchmark = new EvaluationBenchmark { Name = "LongMemEval", Flavor = "oracle", QuestionIds = ["q1"] } },
            LongMemEvalPublication.Flavor("oracle"), size, set, drawnAt);

        Assert.Equal(expected, named.Name);
        Assert.Equal((LongMemEvalSize?)size, named.Benchmark!.Size);
        Assert.Equal(size == LongMemEvalSize.ABTest ? set : null, named.Benchmark.QuestionSet);
    }

    // A later question is asked after everything said before it, the earlier question included, so its history holds that question as a turn.
    [Fact]
    public void ALaterQuestionCarriesTheEarlierOneInItsHistory()
    {
        var questions = EvaluationStructure.BuildQuestions([Said(EvaluationStepKind.Prompt, "Rex."), Said(EvaluationStepKind.Question, "Name?"), Said(EvaluationStepKind.Question, "Again?")]);

        Assert.Equal(new[] { "Question 1", "Question 2" }, questions.Select(question => question.Heading));
        Assert.Equal(3, Assert.Single(Assert.Single(questions[1].Children).Children).Children.Count);
    }
}

// A trial's rows, the one function that decides its next step, the rows Run, Run again and Resume write, and the Trials view's lines.
public sealed class TrialTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 21, 13, 16, 0, TimeSpan.Zero);

    // The dog sample with no caps, so a flow row is about the flow alone.
    private static Evaluation Dog() => new()
    {
        Id = "tc-dog-name-session-break",
        Version = 1,
        Name = "Dog's name across a session break",
        Category = EvaluationCategory.SeparateConversation,
        Model = "Sonnet",
        MemoryType = MemoryParameter.Persistent,
        Runs = 1,
        SavedAt = Start.AddDays(-1),
        SavedBy = "Alex",
        Steps =
        [
            new EvaluationStep { Kind = EvaluationStepKind.Prompt, Text = "My dog's name is Rex." },
            new EvaluationStep { Kind = EvaluationStepKind.WaitUntilRecorded },
            new EvaluationStep { Kind = EvaluationStepKind.NewSession },
            new EvaluationStep { Kind = EvaluationStepKind.Question, Text = "What's my dog's name?", ExpectedAnswer = "Rex", Scoring = QuestionScoring.Contains, MustContain = ["Rex"] }
        ]
    };

    private static TrialStepRow Row(int step, int attempt, string status, int minute, decimal? cost = null)
        => new()
        {
            TrialId = "tr-1",
            StepNumber = step,
            Attempt = attempt,
            Kind = EvaluationStepKinds.Spell(Dog().Steps[step - 1].Kind),
            Status = status,
            StartedAt = Start.AddMinutes(minute),
            RecordedAt = Start.AddMinutes(minute),
            CostUsd = cost
        };

    // What each flow scenario has written by the time the next step is decided, and when the trial was last resumed.
    private static (TrialStepRow[] Rows, DateTimeOffset? ResumedAt) Scenario(string name) => name switch
    {
        "fresh" => (Array.Empty<TrialStepRow>(), null),
        "failed" => (new[] { Row(1, 1, "succeeded", 1), Row(2, 1, "failed", 12) }, null),
        "failed then resumed" => (new[] { Row(1, 1, "succeeded", 1), Row(2, 1, "failed", 12) }, Start.AddMinutes(30)),
        "resumed after a later failure" => (new[] { Row(1, 1, "succeeded", 1), Row(2, 1, "succeeded", 3), Row(3, 1, "succeeded", 3), Row(4, 1, "failed", 4) }, Start.AddMinutes(30)),
        "waiting" => (new[] { Row(1, 1, "succeeded", 1), Row(2, 1, "started", 2) }, null),
        "abandoned turn" => (new[] { Row(1, 1, "started", 1) }, null),
        "all done" => (new[] { Row(1, 1, "succeeded", 1), Row(2, 1, "succeeded", 3), Row(3, 1, "succeeded", 3), Row(4, 1, "succeeded", 4) }, null),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "no such scenario")
    };

    // A trial's next step is decided from the evaluation and its rows alone, so a resumed trial picks up where it stopped.
    [Theory]
    [InlineData("fresh", TrialAction.Run, 1, 1, "")] // nothing has run: step 1, its first attempt
    [InlineData("failed", TrialAction.Finish, 0, 0, TrialStatuses.Failed)] // a step failed in this pass: the trial ends failed and waits for Resume
    [InlineData("failed then resumed", TrialAction.Run, 2, 2, "")] // the failure came before a resume: the step runs again as attempt 2
    [InlineData("resumed after a later failure", TrialAction.Run, 4, 2, "")] // a resume skips every succeeded step and retries the first that did not succeed
    [InlineData("waiting", TrialAction.Continue, 2, 1, "")] // a wait under way is looked at again, not started over
    [InlineData("abandoned turn", TrialAction.Run, 1, 2, "")] // a turn left started by a call that never finished runs again as a new attempt
    [InlineData("all done", TrialAction.Finish, 0, 0, TrialStatuses.Succeeded)] // every step succeeded: the trial succeeds
    public void TheNextStepIsDecidedFromTheCaseAndTheRowsAlone(string scenario, TrialAction action, int step, int attempt, string status)
    {
        var (rows, resumedAt) = Scenario(scenario);

        var next = DecideNextEvaluationStep.From(Dog(), rows, Start, resumedAt, Start.AddMinutes(40));

        Assert.Equal(action, next.Action);
        Assert.Equal(step, next.StepNumber);
        Assert.Equal(attempt, next.Attempt);
        Assert.Equal(status, next.Status);
    }

    // A history loaded a slice per call is picked up where the last call stopped, not loaded again from the start.
    [Fact]
    public void AHistoryLoadUnderWayIsCarriedOnNotStartedOver()
    {
        var benchmark = Dog() with { Steps = [], Benchmark = new EvaluationBenchmark { Name = "LongMemEval", Flavor = "oracle", Revision = "r", QuestionIds = ["q1"] } };
        var loading = new TrialStepRow { TrialId = "tr-1", StepNumber = 1, Attempt = 1, Kind = "loadHistory", Status = "started", StartedAt = Start, RecordedAt = Start };

        var next = DecideNextEvaluationStep.From(benchmark, [loading], Start, null, Start.AddMinutes(1));

        Assert.Equal((TrialAction.Continue, 1, 1, EvaluationStepKind.LoadHistory), (next.Action, next.StepNumber, next.Attempt, next.Step!.Kind));
    }

    // A cost or time cap stops the run before the next step and says which cap, so a trial cannot spend past its limit.
    [Theory]
    [InlineData("cost", TrialStatuses.StoppedCap)] // $0.60 spent against a $0.50 cap: stopped before step 2
    [InlineData("time", TrialStatuses.StoppedCap)] // 91 minutes since it was queued against a 90-minute cap
    [InlineData("time since a resume", "")] // the clock restarted at a resume ten minutes ago, so step 2 trials
    public void ACapStopsTheRunBeforeItsNextStep(string cap, string status)
    {
        var capped = Dog() with { CostCapUsd = 0.5m, TimeCapMinutes = 90 };
        var rows = new[] { Row(1, 1, "succeeded", 1, cap == "cost" ? 0.6m : 0.01m) };
        var now = cap == "cost" ? Start.AddMinutes(5) : Start.AddMinutes(91);
        DateTimeOffset? resumedAt = cap == "time since a resume" ? Start.AddMinutes(81) : null;

        var next = DecideNextEvaluationStep.From(capped, rows, Start, resumedAt, now);

        Assert.Equal(status, next.Status);
        if (status.Length > 0)
            Assert.Contains("cap", next.Reason);
        else
            Assert.Equal(2, next.StepNumber);
    }

    // Each attempt writes a started row and then a finished one; only the latest of each counts.
    [Fact]
    public void EachStepAttemptIsItsLatestRow()
    {
        var latest = TrialStepAttempts.Latest(new[]
        {
            Row(2, 1, "failed", 4),
            Row(1, 1, "started", 1),
            Row(1, 1, "succeeded", 2),
            Row(2, 1, "started", 3),
            Row(2, 2, "started", 5)
        });

        Assert.Equal(
            new[] { "1/1 succeeded", "2/1 failed", "2/2 started" },
            latest.Select(row => $"{row.StepNumber}/{row.Attempt} {row.Status}").ToArray());
    }

    // The ids a turn runs in are the latest ones a succeeded step minted, and a wait looks back to the last turn said before it.
    [Fact]
    public void TheTrialIsInTheConversationTheLatestStepMinted()
    {
        var context = TrialContext.From(new[]
        {
            Row(1, 1, "succeeded", 1) with { ConversationId = "c1", SessionId = "s1", TurnId = "turn-1" },
            Row(3, 1, "succeeded", 3) with { ConversationId = "c2", SessionId = "s2" },
            Row(4, 1, "started", 4) with { ConversationId = "c2", SessionId = "s2", TurnId = "turn-4" }
        });

        Assert.Equal("c2", context.ConversationId);
        Assert.Equal("s2", context.SessionId);
        Assert.Equal("turn-1", context.LastTurnBefore(2));
        Assert.Null(context.LastTurnBefore(1));
    }

    // Each run request is a row of its own with the evaluation as it was, so a run can be played again exactly.
    [Theory]
    [InlineData("queued")] // a first trial: no parent, run 1, the family's exact id and the Eve build that asked
    [InlineData("run again")] // a run again: a new trial id that names the trial it came from
    [InlineData("next run")] // a later run: a new trial id under the first trial, one run on, its fingerprint left for its own first advance
    [InlineData("resume")] // a resume: the same trial id at a new status, with no end
    public void ARunRequestIsARowOfItsOwn(string request)
    {
        var first = TrialRequests.Queued(Dog() with { Runs = 3 }, "tr-1", "claude-sonnet-5-5", "Alex", "1.2026.1021.816", "America/Chicago", Start);
        var later = Start.AddHours(1);

        switch (request)
        {
            case "queued":
                Assert.Equal((TrialStatuses.Queued, "claude-sonnet-5-5", "Sonnet", "persistent", 1, 1, string.Empty, "1.2026.1021.816"),
                    (first.Status, first.Model, first.ModelFamily, first.MemoryType, first.EvaluationVersion, first.RunNumber, first.ParentTrialId, first.EveBuild));
                Assert.Equal(EvaluationJson.Write(Dog() with { Runs = 3 }), first.EvaluationSnapshotJson);
                break;

            case "run again":
                var again = TrialRequests.RunAgain(first, Dog() with { Version = 2 }, "tr-2", "cg-2", "claude-sonnet-5-5", "Alex", "1.2026.1021.816", "America/Chicago", later);
                Assert.Equal(("tr-2", "tr-1", 2, 1, TrialStatuses.Queued), (again.TrialId, again.ParentTrialId, again.EvaluationVersion, again.RunNumber, again.Status));
                Assert.Equal(("cg-2", "none"), (again.RunId, again.MemoryType));
                break;

            case "next run":
                var running = first with { Status = TrialStatuses.Succeeded, FunctionBuild = "source 1a2b", InstructionSha256 = "257c", LearnHeuristicsVersion = "{}" };
                var second = TrialRequests.NextRun(running, "tr-3", later);
                var third = TrialRequests.NextRun(second with { Status = TrialStatuses.Succeeded }, "tr-4", later);
                Assert.Equal(("tr-3", "tr-1", 2, string.Empty), (second.TrialId, second.ParentTrialId, second.RunNumber, second.FunctionBuild));
                Assert.Equal(("tr-4", "tr-1", 3), (third.TrialId, third.ParentTrialId, third.RunNumber));
                break;

            default:
                var failed = TrialRequests.WithStatus(first, TrialStatuses.Failed, "step 2 failed", later, ended: true);
                var resumed = TrialRequests.Resume(failed, "Alex", later.AddMinutes(1));
                Assert.Equal(("tr-1", TrialStatuses.Resumed, (DateTimeOffset?)null, later.AddMinutes(1)), (resumed.TrialId, resumed.Status, resumed.EndedAt, resumed.RecordedAt));
                Assert.Contains("resumed by Alex", resumed.Reason);
                break;
        }
    }

    // Only a failed or stopped trial is resumed; a succeeded one has nothing left to continue.
    [Fact]
    public void ASucceededRunIsNotResumed()
    {
        var done = TrialRequests.Queued(Dog(), "tr-1", "claude-sonnet-5-5", "Alex", "build", "UTC", Start) with { Status = TrialStatuses.Succeeded };

        Assert.Throws<InvalidOperationException>(() => TrialRequests.Resume(done, "Alex", Start));
    }

    // ---- stuck trials ----------------------------------------------------------------------------------

    // Unfinished trials are stuck only when no evepipeline_trial run is active; while one is, every trial is left as it is.
    [Theory]
    [InlineData(0, 2)] // no pipeline running: both unfinished trials are stuck
    [InlineData(1, 0)] // a pipeline running: none is touched
    public void UnfinishedTrialsAreStuckOnlyWithNoActivePipelineRun(int activeRuns, int stuck)
    {
        var unfinished = new[]
        {
            new TrialQueueEntry("tr-1", TrialStatuses.Running, Start, "", Start),
            new TrialQueueEntry("tr-2", TrialStatuses.Queued, Start, "", Start)
        };

        Assert.Equal(stuck, TrialRequests.Stuck(unfinished, activeRuns).Count);
    }

    // The factory's answer is counted by its runs; an answer that cannot be read counts as one, so nothing is marked failed on a guess.
    [Theory]
    [InlineData("""{"value":[]}""", 0)] // no active run
    [InlineData("""{"value":[{"runId":"a"},{"runId":"b"}]}""", 2)] // two active runs
    [InlineData("""{"error":{"code":"x"}}""", 1)] // no run list
    [InlineData("not json", 1)] // unreadable
    public void TheFactorysActiveRunsAreCountedSafely(string body, int count)
        => Assert.Equal(count, TrialRequests.ActiveRunCount(body));

    // The query names evepipeline_trial and every status a run can still call evaluate-run-step from.
    [Fact]
    public void TheActiveRunsQueryAsksForTheTrialPipelineStillRunning()
    {
        var body = TrialRequests.ActiveRunsBody("evepipeline_trial", Start);
        var filters = body["filters"]!.AsArray();

        Assert.Equal("evepipeline_trial", (string)filters[0]!["values"]![0]!);
        Assert.Equal(["Queued", "InProgress", "Canceling"], filters[1]!["values"]!.AsArray().Select(value => (string)value!));
        Assert.Equal("https://management.azure.com/f/queryPipelineRuns?api-version=2018-06-01", TrialRequests.ActiveRunsUri("/f", "2018-06-01"));
    }

    // Which Eve a trial played against is written on its row, so a battery's before and after can be told apart.
    [Fact]
    public void ARunRowRecordsWhichEveItRanAgainst()
    {
        var row = Fingerprinted();

        string command = TrialTable.AppendTrialCommand(row);

        Assert.StartsWith(".set-or-append Trials <|", command);
        foreach (string value in new[] { "1.2026.1021.816", "source 1a2b process 257c5a5c9d7b", "257c5a5c9d7bee46", "battery-1", "tr-0" })
            Assert.Contains(KustoText.Quote(value), command);
        Assert.Contains(KustoText.Quote(row.LearnHeuristicsVersion), command);
        Assert.Contains("Detail = parse_json(DetailJson)", command);
    }

    // The reader takes back every column the command writes, the Detail column's included.
    [Fact]
    public void TheRunReaderReadsBackWhatTheCommandWrites()
    {
        var row = Fingerprinted() with { JudgeModel = "claude-sonnet-5-5" };
        var frames = Frames(
            ["TrialId", "EvaluationId", "EvaluationVersion", "Evaluation", "StartedAt", "StartedBy", "Model", "MemoryType", "Status", "EndedAt", "Detail",
             "ParentTrialId", "RunNumber", "EveBuild", "FunctionBuild", "InstructionSha256", "LearnHeuristicsVersion", "BatteryRunId", "RecordedAt"],
            [row.TrialId, row.EvaluationId, row.EvaluationVersion, row.EvaluationSnapshotJson, Iso(row.StartedAt), row.StartedBy, row.Model, row.MemoryType, row.Status, null,
             "{\"modelFamily\":\"Sonnet\",\"judgeModel\":\"claude-sonnet-5-5\",\"timeZone\":\"America/Chicago\",\"reason\":\"run again of tr-0\",\"source\":\"WORKSTATION\"}",
             row.ParentTrialId, row.RunNumber, row.EveBuild, row.FunctionBuild, row.InstructionSha256, row.LearnHeuristicsVersion, row.BatteryRunId, Iso(row.RecordedAt)]);

        var read = Assert.Single(TrialTable.ReadTrials(KustoTable.Read(frames)));

        Assert.Equal(row, read);
    }

    // A question's step row carries what it expected to hear beside what it heard, unscored, and a priced cost as a real.
    [Fact]
    public void AProbeRowCarriesItsExpectedAnswerUnscored()
    {
        var row = Row(4, 1, "succeeded", 10, 0.0031m) with { ExpectedAnswer = "Rex", Response = "Your dog is Rex.", StagesJson = "{\"scoring\":{\"scored\":false}}" };

        string command = TrialTable.AppendStepCommand(row);
        var read = Assert.Single(TrialTable.ReadSteps(KustoTable.Read(Frames(
            ["TrialId", "StepNumber", "Attempt", "Kind", "Status", "ExpectedAnswer", "Response", "CostUsd", "Stages", "RecordedAt"],
            ["tr-1", 4, 1, "question", "succeeded", "Rex", "Your dog is Rex.", 0.0031, row.StagesJson, Iso(row.RecordedAt)]))));

        Assert.Contains(KustoText.Quote("Rex") + ", " + KustoText.Quote(string.Empty) + ", " + KustoText.Quote(string.Empty) + ", real(0.0031)", command);
        Assert.Equal(("Rex", 0.0031m, EvaluationStepKind.Question, row.StagesJson), (read.ExpectedAnswer, read.CostUsd, read.StepKind, read.StagesJson));
    }

    // A trial reads as a row of the comparison: the Eve build, the family, the last question's answer as it was said, nothing marked, and what it cost.
    [Fact]
    public void ARunComparesAsItsAnswerUnjudged()
    {
        var trial = Fingerprinted() with { Status = TrialStatuses.Succeeded, EndedAt = Start.AddMinutes(2) };
        var row = TrialLines.Compare(trial,
        [
            Row(1, 1, "succeeded", 1, 0.0030m) with { Response = "Got it." },
            Row(4, 1, "succeeded", 2, 0.0031m) with { Response = "Your dog is moose, I think. Rex!", ExpectedAnswer = "Rex" }
        ], time => time.ToString("HH:mm"));

        Assert.Equal(("1.2026.1021.816", "Sonnet", "persistent", "Rex", "120 s", "$0.0061"), (row.Build, row.Model, row.Memory, row.Expected, row.Seconds, row.Cost));
        Assert.Equal(
            new[] { new TextSegment("Your dog is moose, I think. Rex!", false) },
            row.Answer);
    }

    // A trial with no answer says why when it has finished, and only its state while it is on its way, never the reason it was started.
    [Theory]
    [InlineData(TrialStatuses.Failed, "the job could not be started", "the job could not be started")] // finished without an answer: the reason
    [InlineData(TrialStatuses.Running, "run from the Evaluations tab", "running…")] // on its way: the state, not "run from the Evaluations tab"
    [InlineData(TrialStatuses.Queued, "run from the Evaluations tab", "queued…")] // not started yet: the state
    public void ARunWithNoAnswerSaysWhyOrWhereItIs(string status, string reason, string shown)
        => Assert.Equal(
            new[] { new TextSegment(shown, false) },
            TrialLines.Compare(Fingerprinted() with { Status = status, Reason = reason }, [], time => "").Answer);

    // Run queues only the ephemeral trial; the persistent trial comes from it, same version and model and run, and has no trial after it.
    [Fact]
    public void AComparisonPlaysItsArmsInTheirOrderUnderOneGroup()
    {
        var first = TrialRequests.QueuedRun(Dog(), "tr-1", "cg-1", "claude-sonnet-5-5", "Alex", "1.2026.1021.1901", "America/Chicago", Start) with { Source = "WORKSTATION", JudgeModel = "claude-opus-5-5" };
        var second = TrialRequests.NextTrial(first with { Status = TrialStatuses.Succeeded }, "tr-2", Start.AddMinutes(3))!;

        Assert.Equal(("none", "persistent"), (first.MemoryType, second.MemoryType));
        Assert.All(new[] { first, second }, trial => Assert.Equal(("cg-1", "claude-sonnet-5-5", 1, "WORKSTATION", "claude-opus-5-5"), (trial.RunId, trial.Model, trial.EvaluationVersion, trial.Source, trial.JudgeModel)));
        Assert.Equal(MemoryParameter.Persistent, second.TryReadEvaluation()!.MemoryType);
        Assert.Null(TrialRequests.NextTrial(second with { Status = TrialStatuses.Succeeded }, "tr-4", Start.AddMinutes(9)));
        Assert.Null(TrialRequests.NextTrial(Fingerprinted() with { Status = TrialStatuses.Succeeded }, "tr-5", Start));
    }

    // A run plays only the memory types ticked, in order, so an unticked trial is never queued.
    [Theory]
    [InlineData(new[] { MemoryParameter.Persistent }, "persistent", null)] // Persistent alone: it is first and nothing follows it
    [InlineData(new[] { MemoryParameter.None }, "none", null)] // Ephemeral alone: Persistent is not queued after it
    [InlineData(new[] { MemoryParameter.Persistent, MemoryParameter.None }, "none", "persistent")] // both, checked in any order: played in MemoryParameters' order
    public void ARunPlaysOnlyTheCheckedTrials(MemoryParameter[] chosen, string first, string? next)
    {
        var queued = TrialRequests.QueuedRun(Dog(), "tr-1", "cg-1", "claude-sonnet-5-5", "Alex", "1.2026.1021.1901", "America/Chicago", Start, trials: chosen);
        var following = TrialRequests.NextTrial(queued with { Status = TrialStatuses.Succeeded }, "tr-2", Start.AddMinutes(3));

        Assert.Equal(first, queued.MemoryType);
        Assert.Equal(next, following?.MemoryType);
    }

    // The chosen trials ride in Detail, so evaluate-run-step reads them back from the row before it queues the next one.
    [Fact]
    public void TheCheckedTrialsReadBackFromTheRunRow()
    {
        var queued = TrialRequests.QueuedRun(Dog(), "tr-1", "cg-1", "claude-sonnet-5-5", "Alex", "1.2026.1021.1901", "America/Chicago", Start, trials: [MemoryParameter.Persistent]);
        string command = TrialTable.AppendTrialCommand(queued);
        string detail = command[(command.IndexOf("\"{\\\"modelFamily", StringComparison.Ordinal))..];
        detail = System.Text.Json.JsonSerializer.Deserialize<string>(detail[..(detail.IndexOf("\", \"", StringComparison.Ordinal) + 1)])!;

        var frames = Frames(["TrialId", "MemoryType", "Status", "Detail", "StartedAt", "RecordedAt"], [queued.TrialId, queued.MemoryType, queued.Status, detail, Iso(Start), Iso(Start)]);
        var read = Assert.Single(TrialTable.ReadTrials(KustoTable.Read(frames)));

        Assert.Equal(["persistent"], read.RunTrials);
        Assert.Contains("trial 1 of 1", queued.Reason, StringComparison.Ordinal);
    }

    // The run id rides in Detail, so it reads back from the row the Evaluations tab and evaluate-run-step append.
    [Fact]
    public void AComparisonGroupIdReadsBackFromTheRunRow()
    {
        var queued = TrialRequests.QueuedRun(Dog(), "tr-1", "cg-1", "claude-sonnet-5-5", "Alex", "1.2026.1021.1901", "America/Chicago", Start);

        Assert.Contains("\\\"runId\\\":\\\"cg-1\\\"", TrialTable.AppendTrialCommand(queued));
    }

    // One row per run with the trials under the dissertation's headings; a trial not started yet says so, and single trials are left to the list.
    [Fact]
    public void ComparisonGroupsLayTheArmsSideBySide()
    {
        var none = TrialRequests.QueuedRun(Dog(), "tr-1", "cg-1", "claude-sonnet-5-5", "Alex", "1.2026.1021.1901", "America/Chicago", Start) with { Status = TrialStatuses.Succeeded, EndedAt = Start.AddMinutes(2) };
        var single = Fingerprinted() with { TrialId = "tr-9", Status = TrialStatuses.Succeeded };
        var steps = new[] { Row(4, 1, "succeeded", 1, 0.0031m) with { Response = "Your dog is Rex.", ExpectedAnswer = "Rex" } };

        var group = Assert.Single(TrialLines.CompareGroups([none, single], steps, time => "when"));

        Assert.Equal(("cg-1", "1.2026.1021.1901", "Sonnet", "Rex"), (group.GroupId, group.Build, group.Model, group.Expected));
        Assert.Equal((TrialLines.EphemeralHeading, TrialLines.PersistentHeading), (group.Ephemeral.Heading, group.Persistent.Heading));
        Assert.Equal("Your dog is Rex.", string.Concat(group.Ephemeral.Answer.Select(segment => segment.Text)));
        Assert.Equal("120 s · $0.0031", group.Ephemeral.TimeAndCost);
        Assert.Equal("not started yet", Assert.Single(group.Persistent.Answer).Text);
        Assert.Equal(new[] { "tr-1" }, group.Trials.Select(trial => trial.TrialId));
    }

    // A card says when its evaluation last ran and on which build and, per trial of its latest Run, that it answered, never whether rightly, or where the trial is.
    [Fact]
    public void ACardSummarizesTheLatestRunTrialByTrial()
    {
        var none = TrialRequests.QueuedRun(Dog(), "tr-1", "cg-1", "claude-sonnet-5-5", "Alex", "1.2026.1021.1901", "America/Chicago", Start) with { Status = TrialStatuses.Succeeded, EndedAt = Start.AddMinutes(2) };
        var persistent = TrialRequests.NextTrial(none, "tr-3", Start.AddMinutes(4))! with { Status = TrialStatuses.Running };
        var steps = new[]
        {
            Row(4, 1, "succeeded", 1, 0.0011m) with { Response = "I don't know your dog's name.", ExpectedAnswer = "Rex", EndedAt = Start.AddMinutes(2) }
        };

        var card = TrialLines.CardSummary(Dog(), [none, persistent], steps, time => "when");

        Assert.Equal(("when", "Build: 1.2026.1021.1901"), (card.LastTrial, card.Build));
        Assert.Equal(("answered", TrialLines.AnsweredMark), (card.Ephemeral.Verdict, TrialLines.OutcomeOf(none, steps, time => "when").Mark));
        Assert.Equal("running…", card.Persistent.Verdict);
        Assert.Equal((TrialStatuses.Succeeded, TrialStatuses.Running), (card.Ephemeral.Status, card.Persistent.Status));
        Assert.Equal((Start, Start.AddMinutes(2), (DateTimeOffset?)null), (card.Ephemeral.StartedAt, card.Ephemeral.EndedAt, card.Persistent.EndedAt));
        Assert.True(card.AnyUnfinished);
        var never = TrialLines.CardSummary(Dog(), [], [], time => "when");
        Assert.Equal(("never", "", "not run yet", false), (never.LastTrial, never.Build, never.Persistent.Verdict, never.AnyUnfinished));
    }

    // A card's status box says what the trial on its way is doing now, naming each step by what it does rather than by its number alone.
    [Theory]
    [InlineData("none yet", "starting step 1 of 4, saying \"My dog's name is Rex.\"")]                                        // running, no step written
    [InlineData("probing", "step 4 of 4, asking \"What's my dog's name?\" · 12 s")]                                              // a step under way, and for how long
    [InlineData("between steps", "step 2 of 4 done (waiting for the last turn to be recorded); next, starting a new session")] // one step finished, the next not yet written
    [InlineData("retrying", "step 2 of 4 failed (waiting for the last turn to be recorded); trying it again")]                   // a failed step on a trial still running
    public void ACardSaysWhatTheRunOnItsWayIsDoing(string scenario, string doing)
    {
        var trial = TrialRequests.QueuedRun(Dog(), "tr-1", "cg-1", "claude-sonnet-5-5", "Alex", "1.2026.1021.1901", "America/Chicago", Start) with { Status = TrialStatuses.Running };
        TrialStepRow[] rows = scenario switch
        {
            "probing" => [Row(4, 1, "started", 1) with { Prompt = "What's my dog's name?" }],
            "between steps" => [Row(1, 1, "succeeded", 1), Row(2, 1, "succeeded", 1)],
            "retrying" => [Row(1, 1, "succeeded", 1), Row(2, 1, "failed", 1)],
            _ => []
        };

        Assert.Equal($"Ephemeral: {doing}", TrialLines.Doing(trial, rows, Start.AddMinutes(1).AddSeconds(12)));
    }

    // A card names its trial in the one word that tells it apart, under a heading that carries Memory Architecture for every trial.
    [Theory]
    [InlineData(EvaluationWords.EphemeralName, "Ephemeral")]       // "Memory Architecture" goes to the heading here too
    [InlineData(EvaluationWords.PersistentName, "Persistent")] // "Memory Architecture" goes to the heading
    [InlineData("transcript", "transcript")]                        // a name no arm has stays as it is
    public void AnArmsCardNameIsTheWordThatSetsItApart(string name, string cardName)
        => Assert.Equal(cardName, EvaluationWords.CardName(name));

    // A Run stuck between trials, its first trial succeeded and the rest never queued, can be cancelled: each trial not started yet is written failed, cancelled by hand.
    [Fact]
    public void CancelEndsARunStuckBetweenArms()
    {
        var first = TrialRequests.QueuedRun(Dog(), "tr-1", "cg-4344f6266e98", "claude-sonnet-5-5", "Alex", "1.2026.1021.1901", "America/Chicago", Start) with { Status = TrialStatuses.Succeeded, EndedAt = Start.AddMinutes(2) };
        int next = 0;

        var ended = TrialRequests.CancelRunByHand([first], "Alex", Start.AddHours(1), () => $"tr-new-{++next}");

        Assert.Equal(new[] { "persistent" }, ended.Select(trial => trial.MemoryType));
        Assert.All(ended, trial => Assert.Equal((TrialStatuses.Failed, "cg-4344f6266e98", (DateTimeOffset?)Start.AddHours(1)), (trial.Status, trial.RunId, trial.EndedAt)));
    }

    // Cancelling a stuck trial by hand fails it, so the queue stops waiting on it and Resume can still continue it.
    [Fact]
    public void ARunCancelledByHandIsFinishedAndResumable()
    {
        var stuck = TrialRequests.QueuedRun(Dog(), "tr-1", "cg-1", "claude-sonnet-5-5", "Alex", "1.2026.1021.1901", "America/Chicago", Start);

        var ended = TrialRequests.CancelByHand(stuck, "Alex", Start.AddMinutes(30));

        Assert.Equal((TrialStatuses.Failed, Start.AddMinutes(30), "cg-1"), (ended.Status, ended.EndedAt, ended.RunId));
        Assert.True(TrialStatuses.IsFinished(ended.Status));
        Assert.True(TrialStatuses.CanResume(ended.Status));
        Assert.Contains("cancelled by Alex", ended.Reason);
    }

    // A run stays a run when its latest row forgot the id: the read carries the id from any of the trial's rows, and so does its history.
    [Fact]
    public void ARunKeepsItsGroupWhenALaterRowForgotIt()
    {
        var queued = TrialRequests.QueuedRun(Dog(), "tr-1", "cg-ae9dc2904ac8", "claude-sonnet-5-5", "Alex", "1.2026.1021.1901", "America/Chicago", Start);
        var running = queued with { RunId = string.Empty, Status = TrialStatuses.Running, RecordedAt = Start.AddMinutes(1) };

        Assert.Equal("cg-ae9dc2904ac8", TrialHistory.Of([running, queued])!.Latest.RunId);

        var frames = Frames(["TrialId", "Status", "Detail", "StickyRunId", "StartedAt", "RecordedAt"],
            ["tr-1", "running", "{\"reason\":\"started\"}", "cg-ae9dc2904ac8", Iso(Start), Iso(Start.AddMinutes(1))]);
        Assert.Equal("cg-ae9dc2904ac8", Assert.Single(TrialTable.ReadTrials(KustoTable.Read(frames))).RunId);
        Assert.Contains("StickyRunId = take_anyif(RowRunId, isnotempty(RowRunId))", TrialTable.TrialsForEvaluationQuery("tc-dog-name-session-break"));
    }

    // Every query and command evaluate-run-step sends is built with real values and is whole: no keyword bound by let, no empty piece where a value belongs.
    // QueueQuery's `let latest` was a syntax error that failed every trial at its first call, so the checks are shown failing on that shape first.
    [Fact]
    public async Task EveryQueryRunStepSendsIsComplete()
    {
        var sent = new List<string>();
        var store = TrialStore.Kusto(
            (csl, token) => { sent.Add(csl); return Task.FromResult<IReadOnlyList<KustoRow>>([]); },
            (csl, token) => { sent.Add(csl); return Task.CompletedTask; });
        var trial = TrialRequests.QueuedRun(Dog(), "tr-1a2b3c4d5e6f", "cg-7d6cf39839f4", "claude-sonnet-5-5", "Alex", "1.2026.1021.1901", "America/Chicago", Start);

        await store.ReadTrialAsync(trial.TrialId, CancellationToken.None);
        await store.ReadStepsAsync(trial.TrialId, CancellationToken.None);
        await store.ReadRunsAsync(trial.TrialId, CancellationToken.None);
        await store.IsRecordedAsync("turn-1", CancellationToken.None);
        await store.ReadQueueAsync!(CancellationToken.None);
        await store.ReadLastTrialTurnAsync!(CancellationToken.None);
        await store.AppendTrialAsync(trial, CancellationToken.None);
        await store.AppendStepAsync(Row(1, 1, "succeeded", 1, 0.001m) with { TrialId = trial.TrialId, Prompt = "My dog's name is Rex.", Response = "Noted." }, CancellationToken.None);

        Assert.NotEmpty(IncompletePieces("let latest = Trials | take 1;\nlatest | take 1"));
        Assert.NotEmpty(IncompletePieces("Trials | where TrialId ==  | take 1"));
        Assert.Equal(8, sent.Count);
        Assert.All(sent, csl => Assert.Empty(IncompletePieces(csl)));
    }

    // What makes a query text not whole: a let naming a keyword, a let never used, an operator with no operand, an empty list, a trailing pipe.
    private static IReadOnlyList<string> IncompletePieces(string csl)
    {
        var found = new List<string>(KustoReservedWords.ReservedNamesBound(csl).Select(name => $"let {name} binds a keyword"));
        foreach (string name in KustoReservedWords.BoundNames(csl))
            if (System.Text.RegularExpressions.Regex.Matches(csl, $@"(?<![A-Za-z0-9_]){name}(?![A-Za-z0-9_])").Count < 2)
                found.Add($"let {name} is never used");
        foreach (string pattern in new[] { @"\|\s*\|", @"(==|!=|=~)\s*(\||\)|;|$)", @"\bin\s*\(\s*\)", @"\|\s*$", @"\{\s*\}" })
            if (System.Text.RegularExpressions.Regex.IsMatch(csl, pattern))
                found.Add($"matches {pattern}");
        return found;
    }

    // Up to the limit play at once, and of the waiting ones the earliest run's go first.
    [Theory]
    [InlineData("tr-2", 2, null)] // one running and room for two: the earliest waiting trial starts beside it
    [InlineData("tr-3", 2, "cg-2 (tr-2, queued)")] // room for one more only: the later run waits behind the earlier
    [InlineData("tr-3", 3, null)] // room for both waiting trials: the later run starts too
    [InlineData("tr-2", 1, "cg-1 (tr-1, running)")] // the limit reached: nothing starts beside the running trial
    [InlineData("tr-1", 1, null)] // the running trial itself is never blocked by its own row
    public void TheQueueLetsUpToTheLimitPlayEarliestFirst(string trialId, int mostAtOnce, string? blocker)
    {
        TrialQueueEntry[] entries =
        [
            new("tr-1", TrialStatuses.Running, Start, "cg-1", Start),
            new("tr-2", TrialStatuses.Queued, Start.AddSeconds(39), "cg-2", Start.AddSeconds(39)),
            new("tr-3", TrialStatuses.Queued, Start.AddMinutes(2), "cg-3", Start.AddMinutes(2))
        ];

        Assert.Equal(blocker, TrialQueue.Blocker(entries, trialId, mostAtOnce));
    }

    // A serial run plays one trial at a time, pass then memory, whatever room the queue has; a parallel run beside it is not held by it.
    [Theory]
    [InlineData("tr-2", "s-1 (tr-1, running)")] // the next of the serial run waits while its run's first trial runs
    [InlineData("tr-3", "s-1 (tr-1, running)")] // so does every later one of its run
    [InlineData("tr-9", null)] // a parallel run queued after it starts in the room the serial run leaves
    public void ASerialRunPlaysOneTrialAtATime(string trialId, string? blocker)
    {
        TrialQueueEntry[] entries =
        [
            new("tr-1", TrialStatuses.Running, Start, "s-1", Start, RunOrders.Serial, 1, "none"),
            new("tr-2", TrialStatuses.Queued, Start, "s-1", Start, RunOrders.Serial, 1, "persistent"),
            new("tr-3", TrialStatuses.Queued, Start, "s-1", Start, RunOrders.Serial, 2, "none"),
            new("tr-9", TrialStatuses.Queued, Start.AddMinutes(1), "p-1", Start.AddMinutes(1), RunOrders.Parallel, 1, "none")
        ];

        Assert.Equal(blocker, TrialQueue.Blocker(entries, trialId, mostAtOnce: 2));
    }

    // With nothing of its run running, a serial run starts only its first trial by pass then memory, so pass 1 Persistent goes before pass 2 Ephemeral.
    [Theory]
    [InlineData("tr-2", null)] // pass 1 Persistent is next
    [InlineData("tr-3", "s-1 (tr-2, queued)")] // pass 2 Ephemeral waits for it
    public void ASerialRunTakesItsTrialsPassThenMemory(string trialId, string? blocker)
    {
        TrialQueueEntry[] entries =
        [
            new("tr-3", TrialStatuses.Queued, Start, "s-1", Start, RunOrders.Serial, 2, "none"),
            new("tr-2", TrialStatuses.Queued, Start, "s-1", Start, RunOrders.Serial, 1, "persistent")
        ];

        Assert.Equal(blocker, TrialQueue.Blocker(entries, trialId));
    }

    // The order is written on every trial of the run and read back, so evaluate-start-trial in Azure sees what the card chose.
    [Fact]
    public void ARunsOrderTravelsOnEveryTrialOfIt()
    {
        var first = TrialRequests.QueuedRun(Dog() with { Runs = 2 }, "tr-1", "run-1", "claude-sonnet-5-5", "rich", "1.0", "America/Chicago", Start) with { RunOrder = RunOrders.Serial };
        int next = 1;

        var every = TrialRequests.EveryTrial(first, () => $"tr-{++next}", Start);

        Assert.All(every, row => Assert.Equal(RunOrders.Serial, row.RunOrder));
        string command = TrialTable.AppendTrialCommand(every[^1]);
        Assert.Contains("runOrder", command);
        Assert.Contains(RunOrders.Serial, command);
    }

    // A trial's start and success are INFO, a stop at its cap a warning and a failure an error, each naming its run, pass, memory and order; a queued row says nothing.
    [Theory]
    [InlineData(TrialStatuses.Running, "started after waiting its turn", "INFO", "Trial tr-2 (persistent, pass 2 of run run-1, serial) running: started after waiting its turn")] // a start
    [InlineData(TrialStatuses.Failed, "the judge did not answer", "ERROR", "Trial tr-2 (persistent, pass 2 of run run-1, serial) failed: the judge did not answer")] // a failure
    [InlineData(TrialStatuses.StoppedCap, "hit its cap", "WARN", "Trial tr-2 (persistent, pass 2 of run run-1, serial) stopped: cap: hit its cap")] // a cap
    [InlineData(TrialStatuses.Queued, "waiting for run-0 to finish", null, null)] // waiting writes nothing
    public void ATrialsStartEndAndFailuresAreLogsLines(string status, string reason, string? level, string? message)
    {
        var row = new TrialRow { TrialId = "tr-2", MemoryType = "persistent", RunNumber = 2, RunId = "run-1", RunOrder = RunOrders.Serial, Status = status, Reason = reason };

        var line = eve.Functions.TrialLogLine.For(row);

        Assert.Equal(level, line?.Level?.ToUpperInvariant());
        Assert.Equal(message, line?.Message);
    }

    // A failed step is an error line naming its trial, step, kind and attempt with the step's own error; a step that succeeded says nothing.
    [Theory]
    [InlineData(TrialStepStatuses.Failed, "Trial tr-2 step 3 (question, attempt 1) failed: Anthropic answered 529 overloaded")] // a failure
    [InlineData(TrialStepStatuses.Succeeded, null)] // nothing to say
    public void AFailedStepIsAnErrorLine(string status, string? message)
    {
        var row = new TrialStepRow { TrialId = "tr-2", StepNumber = 3, Attempt = 1, Kind = "question", Status = status, Error = status == TrialStepStatuses.Failed ? "Anthropic answered 529 overloaded" : string.Empty };

        Assert.Equal(message, eve.Functions.TrialLogLine.For(row)?.Message);
    }

    // What the owner opened in a queuing run's stand-in, the run and each pass, opens in the written run in its place; a path outside it does not
    // move.
    [Fact]
    public void AStandInsOpenBoxesMoveToTheRunThatReplacesIt()
        => Assert.Equal(
            ["tc-1/run-2", "tc-1/run-2/pass/1", "tc-1/run-2/pass/3"],
            AuthorOpenPaths.Moved(["tc-1/pending", "tc-1/pending/pass/1", "tc-1/pending/pass/3", "tc-1/run-1/pass/1", "tc-1/pendingish"], "tc-1/pending", "tc-1/run-2"));

    // A serial run's order is read from any of its trial's rows, as its run id is, so a row written without it cannot turn the run parallel on the page.
    [Fact]
    public void TheTrialsPageReadsARunsOrderFromAnyOfItsRows()
        => Assert.Contains("StickyRunOrder = take_anyif(RowRunOrder, isnotempty(RowRunOrder))", TrialTable.TrialsForEvaluationQuery("tc-1"));

    // One Play queues one run with every pass of every trial together, the same rows the one-at-a-time queue wrote.
    [Fact]
    public void APlayQueuesEveryPassOfEveryTrialAtOnce()
    {
        var evaluation = Dog() with { Runs = 2 };
        var first = TrialRequests.QueuedRun(evaluation, "tr-1", "run-1", "claude-sonnet-5-5", "rich", "1.0", "America/Chicago", Start);
        int next = 1;

        var every = TrialRequests.EveryTrial(first, () => $"tr-{++next}", Start);

        Assert.Equal(
            ["run-1 none 1", "run-1 persistent 1", "run-1 none 2", "run-1 persistent 2"],
            every.Select(row => $"{row.RunId} {row.MemoryType} {row.RunNumber}").ToArray());
        Assert.All(every, row => Assert.Equal(TrialStatuses.Queued, row.Status));
        Assert.Equal(every.Count, every.Select(row => row.TrialId).Distinct().Count());
    }

    // A queued trial says it is waiting its turn, or what it waits for; the grid shows it queued.
    [Fact]
    public void AQueuedRunSaysWhatItWaitsFor()
    {
        var queued = TrialRequests.QueuedRun(Dog(), "tr-1", "cg-1", "claude-sonnet-5-5", "Alex", "1.2026.1021.1901", "America/Chicago", Start);
        var waiting = TrialRequests.WithStatus(queued, TrialStatuses.Queued, "waiting for cg-0 (tr-0, running) to finish", Start.AddMinutes(1), ended: false);

        Assert.Contains("waiting its turn", TrialLines.WhereItIs(queued));
        Assert.Equal("waiting for cg-0 (tr-0, running) to finish", TrialLines.WhereItIs(waiting));

        var group = Assert.Single(TrialLines.CompareGroups([waiting], [], time => "when"));
        Assert.Equal("queued… waiting for cg-0 (tr-0, running) to finish", Assert.Single(group.Ephemeral.Answer).Text);
    }

    // An evaluation saved now names no memory type, an older version keeps the one it named, and Run plays every trial from the first either way.
    [Theory]
    [InlineData(null, false)] // saved since Run played every arm: no memoryType written
    [InlineData(MemoryParameter.Transcript, true)] // an older version: its memoryType is kept in its JSON and ignored by Run
    public void ARunIgnoresAnyMemoryTypeTheCaseNames(MemoryParameter? named, bool written)
    {
        var evaluation = Dog() with { MemoryType = named };

        Assert.Equal(written, EvaluationJson.Write(evaluation).Contains("\"memoryType\"", StringComparison.Ordinal));
        Assert.Equal(named, EvaluationJson.Read(EvaluationJson.Write(evaluation)).MemoryType);
        Assert.Equal("none", TrialRequests.QueuedRun(evaluation, "tr-1", "cg-1", "claude-sonnet-5-5", "Alex", "b", "UTC", Start).MemoryType);
    }

    private static TrialRow Fingerprinted()
        => TrialRequests.Queued(Dog(), "tr-1", "claude-sonnet-5-5", "Alex", "1.2026.1021.816", "America/Chicago", Start, parentTrialId: "tr-0", batteryRunId: "battery-1") with
        {
            FunctionBuild = "source 1a2b process 257c5a5c9d7b",
            InstructionSha256 = "257c5a5c9d7bee46",
            LearnHeuristicsVersion = "{\"H1\":\"2026-10-01T00:00:00Z\"}",
            Source = "WORKSTATION"
        };

    private static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("o", System.Globalization.CultureInfo.InvariantCulture);

    // A v2 response with one primary result of one row, as Data Explorer sends it.
    private static string Frames(string[] columns, object?[] values)
        => new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["FrameType"] = "DataSetHeader" },
            new System.Text.Json.Nodes.JsonObject
            {
                ["FrameType"] = "DataTable",
                ["TableKind"] = "PrimaryResult",
                ["Columns"] = new System.Text.Json.Nodes.JsonArray(columns.Select(column => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject { ["ColumnName"] = column }).ToArray()),
                ["Rows"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonArray(values.Select(value => value is null ? null : System.Text.Json.Nodes.JsonValue.Create(value)).Select(node => (System.Text.Json.Nodes.JsonNode?)node).ToArray()))
            }).ToJsonString();

    // ---- LongMemEval, the benchmark's files as Deploy downloads them and the commands that will load them ----

    // A file is downloaded again only when the copy here is not provably the one served now.
    [Theory]
    [InlineData("rev", 100L, "rev", 100L, 100L, null, "the copy here is the one served")]
    [InlineData("rev", null, "rev", 100L, 100L, null, "Hugging Face names no size, and the revision and the copy agree")]
    [InlineData("new", 100L, "old", 100L, 100L, "revision old", "a newer revision is served")]
    [InlineData("rev", 100L, "rev", 100L, 90L, "90 bytes", "the copy here was cut short or changed")]
    [InlineData("rev", 120L, "rev", 100L, 100L, "serves 120", "the same revision is served at another size")]
    [InlineData(null, 100L, "rev", 100L, 100L, "no revision", "the source names no revision")]
    [InlineData("rev", 100L, null, null, null, "no copy", "nothing downloaded yet")]
    public void ALongMemEvalFileIsDownloadedOnlyWhenTheCopyHereIsNotTheOneServed(string? served, long? servedBytes, string? recorded, long? recordedBytes, long? fileBytes, string? reason, string equivalenceClass)
    {
        var record = recorded is null ? null : new LongMemEvalLocalFile(recorded, recordedBytes!.Value, 500, DateTimeOffset.UnixEpoch);
        string? needed = LongMemEvalLocalFiles.DownloadNeeded(served, servedBytes, record, fileBytes);

        if (reason is null)
            Assert.True(needed is null, $"{equivalenceClass}: {needed}");
        else
            Assert.True(needed?.Contains(reason, StringComparison.Ordinal) == true, $"{equivalenceClass}: {needed}");
    }

    // The record beside a file reads back as written, and anything unreadable is no record, so the file is fetched again rather than trusted.
    [Theory]
    [InlineData(true, 500, "a record this row wrote")]
    [InlineData(false, 500, "a record cut short")]
    [InlineData(true, 0, "a set counted on import, as MemoryAgentBench's parquet is")]
    public void ALongMemEvalRecordIsTrustedOnlyWhenItReadsWhole(bool whole, int questions, string equivalenceClass)
    {
        var written = new LongMemEvalLocalFile("abc123", 15_000_000, questions, new DateTimeOffset(2026, 10, 30, 12, 0, 0, TimeSpan.Zero));
        string json = LongMemEvalLocalFiles.WriteRecord(written);
        var read = LongMemEvalLocalFiles.ReadRecord(whole ? json : json[..(json.Length / 2)]);

        Assert.True(whole ? read == written : read is null, equivalenceClass);
    }

    // The questions are the elements of the file's top-level array, counted however the file splits across reads.
    [Theory]
    [InlineData(3, 10, "small questions, many to a read")]
    [InlineData(2, 3_000_000, "a question longer than the reading buffer")]
    public async Task ALongMemEvalFileCountsItsQuestionsWithoutHoldingTheFile(int questions, int contentLength, string equivalenceClass)
    {
        string question = "{\"question_id\":\"q\",\"haystack_sessions\":[[{\"role\":\"user\",\"content\":\"" + new string('x', contentLength) + "\"}]]}";
        byte[] file = System.Text.Encoding.UTF8.GetBytes("[" + string.Join(",", Enumerable.Repeat(question, questions)) + "]");

        int counted = await LongMemEvalLocalFiles.CountQuestionsAsync(new System.IO.MemoryStream(file), CancellationToken.None);
        Assert.True(counted == questions, $"{equivalenceClass}: counted {counted}");
    }

    // Each set stages under its own names, so two sets never share a table.
    [Fact]
    public void ALongMemEvalSetIsIngestedIntoItsOwnStagingTable()
    {
        var flavor = LongMemEvalPublication.Flavor("s");
        string command = LongMemEvalPublication.IngestCommand(flavor, "https://example/file");

        Assert.StartsWith(".ingest async into table LongMemEvalSInstances (h'https://example/file')", command, StringComparison.Ordinal);
        Assert.Contains("\"ConstValue\":\"s\"", command, StringComparison.Ordinal);
    }

    // M is split in batches by question so no one query on the one-node cluster holds the whole file; oracle needs one pass.
    [Theory]
    [InlineData("oracle", 0, false, "a set split in one pass")]
    [InlineData("m", 3, true, "a set split in batches")]
    public void ALongMemEvalSetIsSplitInItsBatches(string set, int batch, bool filtered, string equivalenceClass)
    {
        string command = LongMemEvalPublication.AppendNewTurnsCommand(LongMemEvalPublication.Flavor(set), batch, "rev", DateTimeOffset.UnixEpoch);
        Assert.True(command.Contains($"hash(tostring(Instance.question_id), 10) == {batch}", StringComparison.Ordinal) == filtered, equivalenceClass);
    }

    // A set is loaded again only when Data Explorer does not already hold exactly the file on this machine.
    [Theory]
    [InlineData("rev", 500, 10L, null, "the stored set is the file here")]
    [InlineData("old", 500, 10L, "revision old", "the stored set is an older revision")]
    [InlineData("rev", 499, 10L, "499 questions", "the stored set is short a question")]
    [InlineData(null, 0, 10L, "no Oracle questions", "nothing of the set is stored")]
    [InlineData("rev", 500, 0L, "no turns", "questions without their turns")]
    public void ALongMemEvalSetIsLoadedOnlyWhenDataExplorerDoesNotHoldTheFileHere(string? storedRevision, int storedQuestions, long turns, string? reason, string equivalenceClass)
    {
        var file = new LongMemEvalLocalFile("rev", 100, 500, DateTimeOffset.UnixEpoch);
        (string, string, int)[] stored = storedRevision is null ? [] : [("oracle", storedRevision, storedQuestions)];
        string? needed = LongMemEvalPublication.LoadNeeded(file, stored, LongMemEvalPublication.Flavor("oracle"), turns);

        Assert.True(reason is null ? needed is null : needed?.Contains(reason, StringComparison.Ordinal) == true, $"{equivalenceClass}: {needed}");
    }

    // A chunk's questions go straight into Questions, skipping any of the set's already there, so a chunk sent twice or an import resumed adds each question once.
    [Fact]
    public void AChunksQuestionsAreAppendedOnceEachStraightToQuestions()
    {
        string command = LongMemEvalPublication.AppendQuestionsCommand(LongMemEvalPublication.Flavor("oracle"), 0, "rev", DateTimeOffset.UnixEpoch);

        Assert.StartsWith($".set-or-append async {EveTables.Questions} <|", command, StringComparison.Ordinal);
        Assert.Contains($"join kind=leftanti ({EveTables.Questions} | where Flavor == \"oracle\" | project QuestionId) on QuestionId", command, StringComparison.Ordinal);
    }

    // A set is cut into chunks a question at a time, the questions already loaded skipped, each chunk closing at its count or its size.
    [Theory]
    [InlineData(2, 1_000_000, "", "1:a,b|2:c,d|3:e")] // closed by count
    [InlineData(10, 1_000_000, "b,c", "1:a,d,e")] // the loaded skipped, so an import that stopped resumes
    [InlineData(10, 60, "", "1:a,b|2:c,d|3:e")] // closed by size before by count
    public void ASetIsCutIntoChunksTheLoadedSkipped(int maxQuestions, long maxChars, string loaded, string expected)
    {
        using var file = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            "[" + string.Join(",", new[] { "a", "b", "c", "d", "e" }.Select(id => $"{{\"question_id\":\"{id}\",\"x\":1}}")) + "]"));
        var skip = loaded.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

        var chunks = BenchmarkChunks.SplitAsync(file, skip, maxQuestions, maxChars).ToBlockingEnumerable().ToArray();

        Assert.Equal(expected, string.Join("|", chunks.Select(chunk => $"{chunk.Number}:{string.Join(",", chunk.QuestionIds)}")));
        Assert.All(chunks, chunk => Assert.Equal(chunk.QuestionIds.Count, System.Text.Json.JsonDocument.Parse(chunk.Json).RootElement.GetArrayLength()));
    }

    // Every benchmark question carries a common Type beside its own category; LongMemEval's six types fold onto its five abilities.
    [Theory]
    [InlineData("single-session-preference", false, "information extraction")] // a single-session type
    [InlineData("multi-session", false, "multi-session reasoning")] // a type with an ability of its own
    [InlineData("temporal-reasoning", true, "abstention")] // an abstention question, whatever its type
    [InlineData("a-new-type", false, "a-new-type")] // a category with no mapping keeps its own name
    public void ABenchmarkQuestionsCommonTypeComesFromItsOwnCategory(string category, bool isAbstention, string type)
        => Assert.Equal(type, BenchmarkTypes.Of(BenchmarkTypes.LongMemEval, category, isAbstention));

    // LoCoMo is rewritten as LongMemEval instances: one per answered question, speaker A as the user, a speaker's run of lines joined, its
    // evidence marked, its dates in LongMemEval's form, and the adversarial question left out.
    [Fact]
    public void LoCoMoIsRewrittenAsLongMemEvalInstances()
    {
        const string locomo = """
            [{ "sample_id": "conv-1",
               "conversation": { "speaker_a": "Caroline", "speaker_b": "Melanie",
                 "session_1_date_time": "1:56 pm on 8 May, 2023",
                 "session_1": [
                   { "speaker": "Caroline", "dia_id": "D1:1", "text": "Hey Mel!" },
                   { "speaker": "Caroline", "dia_id": "D1:2", "text": "I went to a support group." },
                   { "speaker": "Melanie", "dia_id": "D1:3", "text": "That's great.", "blip_caption": "a photo of a lake" } ] },
               "qa": [
                 { "question": "When did Caroline go to the support group?", "answer": "7 May 2023", "evidence": ["D1:2"], "category": 2 },
                 { "question": "What did Melanie paint?", "evidence": ["D1:3"], "category": 5, "adversarial_answer": "a lake" } ] }]
            """;

        var instances = LoCoMoConversion.Convert(locomo);
        var instance = instances.Single()!.AsObject();
        var turns = instance["haystack_sessions"]![0]!.AsArray();

        Assert.Equal("conv-1_q001", instance["question_id"]!.GetValue<string>());
        Assert.Equal("temporal", instance["question_type"]!.GetValue<string>());
        Assert.Equal("2023/05/08 (Mon) 13:56", instance["question_date"]!.GetValue<string>());
        Assert.Equal(new[] { "user", "assistant" }, turns.Select(turn => turn!["role"]!.GetValue<string>()));
        Assert.Equal("Hey Mel!\nI went to a support group.", turns[0]!["content"]!.GetValue<string>());
        Assert.Equal("That's great. [shares an image: a photo of a lake]", turns[1]!["content"]!.GetValue<string>());
        Assert.Equal(new[] { true, false }, turns.Select(turn => turn!["has_answer"]!.GetValue<bool>()));
        Assert.Equal("conv-1_session_1", instance["answer_session_ids"]![0]!.GetValue<string>());
        Assert.Equal(BenchmarkTypes.TemporalReasoning, BenchmarkTypes.Of(BenchmarkTypes.For("LoCoMo"), "temporal", isAbstention: false));
        Assert.Equal("open-domain", BenchmarkTypes.Of(BenchmarkTypes.For("LoCoMo"), "open-domain", isAbstention: false));
    }

    // A MemoryAgentBench document is cut at the last paragraph break before about 4,000 tokens, else a line, else a sentence, else at the size.
    [Theory]
    [InlineData("\n\n", 8_998)] // a paragraph break past half way is where the first chunk ends, the break trimmed
    [InlineData("\n", 8_999)] // a line break when there is no paragraph break
    [InlineData(". ", 8_999)] // a sentence's end when there is neither, its full stop kept
    [InlineData("", MemoryAgentBenchConversion.ChunkCharacters)] // no break at all: cut at the size
    public void AMemoryAgentBenchDocumentIsCutIntoChunksAtItsBreaks(string mark, int firstLength)
    {
        string text = new string('a', 9_000 - mark.Length) + mark + new string('b', 20_000);

        var chunks = MemoryAgentBenchConversion.Chunks(text);

        Assert.Equal(firstLength, chunks[0].Length);
        Assert.All(chunks, chunk => Assert.True(chunk.Length <= MemoryAgentBenchConversion.ChunkCharacters));
        Assert.Equal(29_000 - mark.Length, string.Concat(chunks).Count(letter => letter is 'a' or 'b'));
    }

    // A MemoryAgentBench row becomes one instance per question, each carrying the whole document as chunk sessions of a user turn and Eve's
    // acknowledgement, a minute apart, asked a minute after the last; its answers all named; LongMemEval's own copies left out.
    [Fact]
    public void AMemoryAgentBenchRowIsRewrittenAsInstancesThatShareItsDocument()
    {
        MemoryAgentBenchRow[] rows =
        [
            new("Alice lives in Paris.\n\nLater, Alice moved to Rome.", ["Where does Alice live?", "Who moved?"], [["Rome"], ["Alice", "alice", "Alice"]], "factconsolidation_sh_6k"),
            new("a LongMemEval history", ["q"], [["a"]], "longmemeval_s_star")
        ];

        var instances = MemoryAgentBenchConversion.Instances(rows, "conflict-resolution").ToArray();

        Assert.Equal(new[] { "factconsolidation_sh_6k_r001_q001", "factconsolidation_sh_6k_r001_q002" }, instances.Select(instance => instance["question_id"]!.ToString()));
        Assert.Equal(2, MemoryAgentBenchConversion.QuestionCount(rows));
        Assert.Equal("Any of: Alice | alice", instances[1]["answer"]!.ToString());
        Assert.Equal("2025/01/01 (Wed) 09:01", instances[0]["question_date"]!.ToString());
        var session = instances[0]["haystack_sessions"]![0]!.AsArray();
        Assert.Equal("Please remember this, part 1 of 1:\n\nAlice lives in Paris.\n\nLater, Alice moved to Rome.", session[0]!["content"]!.ToString());
        Assert.Equal(MemoryAgentBenchConversion.Acknowledgement, session[1]!["content"]!.ToString());
        Assert.Equal(BenchmarkTypes.KnowledgeUpdate, BenchmarkTypes.Of(BenchmarkTypes.For("MemoryAgentBench"), "conflict-resolution", false));
        Assert.Equal("MemoryAgentBench", ContestedQuestionsTable.SourceOf("factconsolidation_sh_6k_r001_q001"));
        Assert.Equal("Hugging Face", LongMemEvalPublication.Flavor("mab-cr").SourceName);
    }

    // A MemoryAgentBench row read back from Data Explorer's staging table: its questions and its lists of acceptable answers from dynamic columns.
    [Fact]
    public void AMemoryAgentBenchRowIsReadBackFromItsStagingTable()
    {
        var row = KustoTable.Read("""
            {"Tables":[{"TableName":"Table_0","Columns":[{"ColumnName":"Context"},{"ColumnName":"Questions"},{"ColumnName":"Answers"},{"ColumnName":"Source"}],
            "Rows":[["Alice moved to Rome.",["Where does Alice live?","Who moved?"],[["Rome"],["Alice","alice"]],"factconsolidation_sh_6k"]]}]}
            """).Single();

        var read = MemoryAgentBenchStaging.ReadRow(row);

        Assert.Equal(new[] { "Where does Alice live?", "Who moved?" }, read.Questions);
        Assert.Equal(new[] { "Alice", "alice" }, read.Answers[1]);
        Assert.Equal("factconsolidation_sh_6k", read.Source);
        Assert.Contains("format='parquet'", MemoryAgentBenchStaging.IngestCommand(LongMemEvalPublication.Flavor("mab-cr"), "https://blob"), StringComparison.Ordinal);
    }

    // PerLTQA's character is the user: the profile and relationships told first, then each event and dialogue in date order, the character's lines
    // as the user's and another's as the other side's, named; a question's evidence marks the session that tells its memory; a character with
    // no memory is left out.
    [Fact]
    public void PerLTQAIsToldAsTheCharactersOwnHistory()
    {
        const string memory = """
            {"Zhang Xiaohong": {"profile_description": "I am Xiaohong, an engineer.",
              "social_relationship": {"4_0": {"Supporting Characters": "Zhang Xiaoming", "Description": "her younger brother", "Relationship": "younger brother"}},
              "events": {"4_0_0": {"content": "Xiaoming came to ask for advice.", "Creation Time": "May 12, 2022"}},
              "dialogues": {"4_0_0#0": {"events": "4_0_0", "contents": {"2022-05-12 10:00": [
                "Zhang Xiaoming: I'm overwhelmed.", "Zhang Xiaoming: Work and home.", "Zhang Xiaohong: Try a training course."]}}}}}
            """;
        const string questions = """
            [{"Zhang Xiaohong": {"profile": [{"Question": "What is her job?", "Answer": "Engineer", "Reference Memory": "Title"}],
              "social_relationship": [{"4_0": [{"Question": "Who is her brother?", "Answer": "Zhang Xiaoming", "Reference Memory": "['4_0']"}]}],
              "events": [{"4_0_0": [{"Question": "Who asked for advice?", "Answer": "Xiaoming", "Reference Memory": "['4_0_0']"}]}],
              "dialogues": [{"4_0_0#0": [{"Question": "What did she suggest?", "Answer": "A training course", "Reference Memory": "['4_0_0#0']"}]}]}},
             {"dragon beautiful": {"profile": [{"Question": "q", "Answer": "a", "Reference Memory": "Title"}]}}]
            """;

        var instances = PerLTQAConversion.Instances(memory, questions).ToArray();

        Assert.Equal(new[] { "perltqa_01_profile_0001", "perltqa_01_social-relationship_0001", "perltqa_01_event_0001", "perltqa_01_dialogue_0001" },
            instances.Select(instance => instance["question_id"]!.ToString()));
        Assert.Equal(4, PerLTQAConversion.QuestionCount(memory, questions));
        var sessions = instances[0]["haystack_sessions"]!.AsArray();
        Assert.Equal(4, sessions.Count);
        Assert.Equal("I am Xiaohong, an engineer.", sessions[0]![0]!["content"]!.ToString());
        Assert.Equal("2022/05/11 (Wed) 09:00", instances[0]["haystack_dates"]![0]!.ToString());
        var dialogue = sessions[3]!.AsArray();
        Assert.Equal("assistant", dialogue[0]!["role"]!.ToString());
        Assert.Equal("Zhang Xiaoming: I'm overwhelmed.\nZhang Xiaoming: Work and home.", dialogue[0]!["content"]!.ToString());
        Assert.Equal("Try a training course.", dialogue[1]!["content"]!.ToString());
        Assert.Equal(new[] { "perltqa_zhang-xiaohong_relationships" }, instances[1]["answer_session_ids"]!.AsArray().Select(id => id!.ToString()));
        Assert.Equal(new[] { "perltqa_zhang-xiaohong_dialogue_4_0_0#0_2022-05-12_10-00" }, instances[3]["answer_session_ids"]!.AsArray().Select(id => id!.ToString()));
        Assert.Equal("PerLTQA", ContestedQuestionsTable.SourceOf("perltqa_01_event_0001"));
        Assert.Equal(BenchmarkTypes.InformationExtraction, BenchmarkTypes.Of(BenchmarkTypes.For("PerLTQA"), "dialogue", false));
    }

    // Deleting an evaluation deletes its runs: steps and judgments by trial first, then trials, runs and reports by evaluation, every id named.
    [Fact]
    public void ADeletedEvaluationsRunsAreDeletedTrialRowsFirst()
    {
        var commands = EvaluationDeletion.Commands(["tc-1"], ["tr-a", "tr-b"]);

        Assert.Equal(new[] { "TrialSteps", "Judgments", "Trials", "Runs", "Reports" }, commands.Select(command => command.Command.Split(' ')[2]));
        Assert.Equal(".delete table TrialSteps records <| TrialSteps | where TrialId in (\"tr-a\", \"tr-b\")", commands[0].Command);
        Assert.Equal(".delete table Runs records <| Runs | where EvaluationId in (\"tc-1\")", commands[3].Command);
        Assert.Contains("where isnotnull(Evaluation.deletedAt)", EvaluationDeletion.DeletedIdsQuery, StringComparison.Ordinal);
    }

    // Deleting one run takes its trials' steps, judgments and rows, then its run row and reports, and nothing of the evaluation's other runs.
    [Fact]
    public void ADeletedRunTakesItsTrialsThenItsRunAndReports()
    {
        var commands = EvaluationDeletion.RunCommands("run-1", ["tr-a", "tr-b", "tr-a"]);

        Assert.Equal(new[] { "TrialSteps", "Judgments", "Trials", "Runs", "Reports" }, commands.Select(command => command.Command.Split(' ')[2]));
        Assert.Equal(".delete table Trials records <| Trials | where TrialId in (\"tr-a\", \"tr-b\")", commands[2].Command);
        Assert.Equal(".delete table Runs records <| Runs | where RunId == \"run-1\"", commands[3].Command);
        Assert.Throws<ArgumentException>(() => EvaluationDeletion.RunCommands(" ", ["tr-a"]));
    }

    // Trial users of deleted evaluations takes every trial a trial user names that no kept evaluation holds, once each, and nothing a kept evaluation holds.
    [Fact]
    public void PurgeUsersTakesOnlyTrialsNoKeptEvaluationHolds()
    {
        var userTrials = new[] { "tr-aaaaaaaaaaaa-1", "tr-aaaaaaaaaaaa-2", "tr-bbbbbbbbbbbb-1", "tr-cccccccccccc-1" }.Select(eve.Purge.TrialUserNames.TrialIdOf);

        Assert.Equal(new[] { "tr-aaaaaaaaaaaa", "tr-cccccccccccc" }, EvaluationDeletion.UnkeptTrialIds(userTrials, ["tr-bbbbbbbbbbbb"]));
        Assert.Contains("isnull(Evaluation.deletedAt)", EvaluationDeletion.KeptTrialIdsQuery, StringComparison.Ordinal);
        Assert.Equal("Trial users of deleted evaluations: 2 users, 7 turns",
            eve.Purge.TrialUserNames.UnkeptTrialUsersLabel([new eve.Purge.PurgeUser("tr-aaaaaaaaaaaa-1", "", 3), new eve.Purge.PurgeUser("tr-cccccccccccc-1", "", 4)]));
    }

    // Every benchmark a set names has a short reference for its box on Benchmarks.
    [Fact]
    public void EveryBenchmarkHasAShortReferenceForItsBox()
        => Assert.All(LongMemEvalPublication.Flavors.Select(flavor => flavor.Benchmark).Distinct(), benchmark => Assert.NotEmpty(BenchmarkSources.ShortReference(benchmark)));

    // BEAM's gathered conversations: a session's date is the one its user names, carried to the sessions after it; the generator's turn marks
    // are cut; an answer is whichever field its ability keeps it in; evidence marks the turns the question cites; abstention ids end "_abs".
    [Fact]
    public void BEAMIsRewrittenFromItsGatheredConversations()
    {
        const string gathered = """
            [{"conversation": 1,
              "chat": [{"batch_number": 1, "time_anchor": null, "turns": [
                [{"role": "user", "id": 0, "time_anchor": "March-15-2024", "content": "My first sprint ends on March 29. ->-> 1,1"},
                 {"role": "assistant", "id": 1, "content": "Noted, March 29."}],
                [{"role": "user", "id": 2, "content": "Add a notes column. ->-> 1,2"},
                 {"role": "assistant", "id": 3, "content": "Done."}]]}],
              "probing_questions": {
                "abstention": [{"question": "What did the feedback change?", "ideal_response": "Nothing in the chat says."}],
                "information_extraction": [{"question": "When does my first sprint end?", "answer": "March 29.", "source_chat_ids": [0]}],
                "contradiction_resolution": [{"question": "Did I add columns?", "ideal_answer": "You said both.", "source_chat_ids": {"first_statement": [2], "second_statement": [99]}}]}}]
            """;

        var instances = BEAMConversion.Instances(gathered, "100K").ToArray();

        Assert.Equal(new[] { "beam_100k_001_abstention_01_abs", "beam_100k_001_information_extraction_01", "beam_100k_001_contradiction_resolution_01" },
            instances.Select(instance => instance["question_id"]!.ToString()));
        Assert.Equal(3, BEAMConversion.QuestionCount(gathered));
        Assert.Equal("Nothing in the chat says.", instances[0]["answer"]!.ToString());
        Assert.Equal("information-extraction", instances[1]["question_type"]!.ToString());
        Assert.Equal(new[] { "2024/03/15 (Fri) 09:00", "2024/03/15 (Fri) 09:01" }, instances[1]["haystack_dates"]!.AsArray().Select(date => date!.ToString()));
        Assert.Equal("2024/03/16 (Sat) 09:00", instances[1]["question_date"]!.ToString());
        var first = instances[1]["haystack_sessions"]![0]!.AsArray();
        Assert.Equal("My first sprint ends on March 29.", first[0]!["content"]!.ToString());
        Assert.True(first[0]!["has_answer"]!.GetValue<bool>());
        Assert.Equal(new[] { "beam_100k_001_b01_s001" }, instances[1]["answer_session_ids"]!.AsArray().Select(id => id!.ToString()));
        Assert.Equal(new[] { "beam_100k_001_b01_s002" }, instances[2]["answer_session_ids"]!.AsArray().Select(id => id!.ToString()));
        Assert.Equal("BEAM", ContestedQuestionsTable.SourceOf("beam_100k_001_information_extraction_01"));
        Assert.Equal(BenchmarkTypes.InformationExtraction, BenchmarkTypes.Of(BenchmarkTypes.For("BEAM"), "information-extraction", false));
    }

    // Purging a set takes only its own questions and every file its download left, the companion's included where it has one.
    [Theory]
    [InlineData("oracle", 2)]   // one file and its record
    [InlineData("perltqa", 4)]  // a companion file and its record too
    public void PurgingASetTakesOnlyItsQuestionsAndItsFiles(string flavorId, int files)
    {
        var flavor = LongMemEvalPublication.Flavors.Single(each => each.Id == flavorId);

        Assert.Equal(files, LongMemEvalLocalFiles.SetFiles("folder", flavor).Count);
        Assert.EndsWith($"| where Flavor != \"{flavorId}\"", LongMemEvalPublication.RemoveQuestionsCommand(flavor), StringComparison.Ordinal);
    }

    // A pass stages only its share of the set's questions and only those not staged yet, so a pass run twice stages nothing twice.
    [Fact]
    public void AStagingPassTakesItsShareOfTheQuestionsNotYetStaged()
    {
        string command = StagedBenchmarkTurns.StageCommand("oracle", 3, DateTimeOffset.UnixEpoch);

        Assert.StartsWith($".set-or-append async {EveTables.StagedBenchmarkTurns} <|", command, StringComparison.Ordinal);
        Assert.Contains($"| where Flavor == \"oracle\" and hash(QuestionId, {StagedBenchmarkTurns.Passes}) == 3", command, StringComparison.Ordinal);
        Assert.Contains($"join kind=leftanti ({EveTables.StagedBenchmarkTurns} | where Flavor == \"oracle\" | distinct QuestionId) on QuestionId", command, StringComparison.Ordinal);
    }

    // Staged turns belong to no person, so a person's recall can never read them; the staged columns name no user.
    [Fact]
    public void StagedTurnsCarryNoUser()
        => Assert.DoesNotContain("UserId", StagedBenchmarkTurns.Schema, StringComparison.Ordinal);

    // Purging a set on Benchmarks takes its staged turns and leaves every other set's, the only purge that touches the master copy.
    [Fact]
    public void PurgingASetKeepsEveryOtherSetsStagedTurns()
        => Assert.EndsWith($"{EveTables.StagedBenchmarkTurns} | where Flavor != \"oracle\"", StagedBenchmarkTurns.RemoveCommand("oracle"), StringComparison.Ordinal);

    // A set's card says how many of its questions are ready of how many it holds.
    [Fact]
    public void TheCardSaysHowManyQuestionsAreReady()
        => Assert.Equal("1 of 500 questions ready", StagedBenchmarkTurns.ReadyLine(1, 500));

    // A contest is filed under the benchmark its id belongs to, and cites that benchmark's paper.
    [Theory]
    [InlineData("conv-26_q003", "LoCoMo")] // the shape LoCoMo's rewrite gives an id
    [InlineData("gpt4_e414231f", "LongMemEval")] // any other id
    public void AContestIsFiledUnderItsOwnBenchmark(string questionId, string source)
    {
        Assert.Equal(source, ContestedQuestionsTable.SourceOf(questionId));
        Assert.Contains(source == "LoCoMo" ? "Maharana" : "Wu", ContestedQuestionsTable.ReferenceOf(source), StringComparison.Ordinal);
    }

    // LoCoMo is the fourth set on the one benchmarks page, downloaded from GitHub, its title its own name, its rows tagged LoCoMo.
    [Fact]
    public void LoCoMoIsTheFourthSetDownloadedFromGitHubAndTaggedLoCoMo()
    {
        var locomo = LongMemEvalPublication.Flavor("locomo");

        Assert.Equal(new[] { "LongMemEval Oracle", "LongMemEval S", "LongMemEval M", "LoCoMo", "MemoryAgentBench Conflict Resolution",
            "MemoryAgentBench Accurate Retrieval", "MemoryAgentBench Test-Time Learning", "MemoryAgentBench Long-Range Understanding", "PerLTQA", "BEAM 100K", "BEAM 500K", "BEAM 1M" },
            LongMemEvalPublication.Flavors.Select(flavor => flavor.Title));
        Assert.StartsWith("https://raw.githubusercontent.com/snap-research/locomo/", LongMemEvalPublication.FileUrl(locomo), StringComparison.Ordinal);
        Assert.Equal("locomo10.longmemeval.json", locomo.LoadedFileName);
        Assert.Equal("GitHub", locomo.SourceName);
        Assert.Equal(new[] { 500, 500, 500, 1540, 800, 0, 0, 0, 8593, 400, 700, 700 }, LongMemEvalPublication.Flavors.Select(flavor => flavor.PublishedQuestions));
        Assert.Equal("Hugging Face", LongMemEvalPublication.Flavor("oracle").SourceName);
        Assert.Equal("LongMemEvalConflictResolutionInstances", LongMemEvalPublication.InstancesTable(LongMemEvalPublication.Flavor("mab-cr")));
        Assert.Equal("Importing MemoryAgentBench, 'Conflict Resolution'", LongMemEvalPublication.Flavor("mab-cr").ActivityLine("Import"));
        Assert.Equal("Staging LoCoMo", locomo.ActivityLine("Stage"));
        Assert.Contains("Benchmark = \"LoCoMo\"", LongMemEvalPublication.AppendQuestionsCommand(locomo, 0, "rev", DateTimeOffset.UnixEpoch), StringComparison.Ordinal);
    }

    // A LongMemEval load writes its rows into the shared tables, each tagged LongMemEval and given its common Type.
    [Fact]
    public void ALongMemEvalLoadTagsItsRowsWithTheBenchmarkAndTheCommonType()
    {
        string questions = LongMemEvalPublication.AppendQuestionsCommand(LongMemEvalPublication.Flavor("oracle"), 0, "rev", DateTimeOffset.UnixEpoch);
        string turns = LongMemEvalPublication.AppendNewTurnsCommand(LongMemEvalPublication.Flavor("oracle"), 0, "rev", DateTimeOffset.UnixEpoch);

        Assert.Contains("Benchmark = \"LongMemEval\"", questions, StringComparison.Ordinal);
        Assert.Contains("Type = case(IsAbstention, \"abstention\", QuestionType == \"single-session-user\", \"information extraction\"", questions, StringComparison.Ordinal);
        Assert.Contains("Benchmark = \"LongMemEval\", SessionKey", turns, StringComparison.Ordinal);
        Assert.StartsWith($".set-or-append async {EveTables.Conversations} <|", turns, StringComparison.Ordinal);
    }

    // A trial as History reads it: which run it is in, which memory it played under, and how it stands.
    // A run that left a question out numbers the rest by their place in the evaluation, so each answer stays under its own question.
    [Fact]
    public void ARunsQuestionsAreNumberedByTheEvaluationsOrder()
    {
        var run = RunTable.Group([RunTrial("tr-1", "run-1", MemoryParameter.Persistent, TrialStatuses.Succeeded, 1, 4)], Start.AddHours(1)).Single();
        var steps = new[] { RunStep("tr-1", 4, 1, EvaluationStepKind.Question, "q-1", "First.", 2), RunStep("tr-1", 12, 1, EvaluationStepKind.Question, "q-3", "Third.", 2) };

        Assert.Equal(new[] { 1, 3 }, RunTable.Questions(run, steps, ["q-1", "q-2", "q-3"]).Select(question => question.Number));
    }

    private static TrialRow RunTrial(string trialId, string runId, MemoryParameter memory, string status, int startedMinute, int? endedMinute)
        => new()
        {
            TrialId = trialId,
            EvaluationId = Dog().Id,
            EvaluationSnapshotJson = EvaluationJson.Write(Dog()),
            RunId = runId,
            MemoryType = EvaluationWords.MemoryType(memory),
            Status = status,
            StartedBy = "Alex",
            StartedAt = Start.AddMinutes(startedMinute),
            EndedAt = endedMinute is { } ended ? Start.AddMinutes(ended) : null,
            RecordedAt = Start.AddMinutes(endedMinute ?? startedMinute)
        };

    private static TrialStepRow RunStep(string trialId, int step, int attempt, EvaluationStepKind kind, string questionId, string response, int minute)
        => new()
        {
            TrialId = trialId,
            StepNumber = step,
            Attempt = attempt,
            Kind = EvaluationStepKinds.Spell(kind),
            Status = TrialStepStatuses.Succeeded,
            StartedAt = Start.AddMinutes(minute),
            EndedAt = Start.AddMinutes(minute).AddSeconds(12),
            Prompt = "When did I adopt Rex?",
            Response = response,
            ExpectedAnswer = kind == EvaluationStepKind.Question ? "In March" : string.Empty,
            CostUsd = 0.01m,
            StagesJson = $"{{\"benchmark\":{{\"questionId\":\"{questionId}\",\"questionType\":\"temporal-reasoning\"}}}}",
            RecordedAt = Start.AddMinutes(minute).AddSeconds(12)
        };

    // A trial's score is the mean of its scored answers out of ten; a partly judged trial says how many, and one with none reads Unscored.
    [Theory]
    [InlineData(new[] { 9, 9 }, "7.5")] // every answer scored
    [InlineData(new[] { 9, -1 }, "7.5 (1 of 2 scored)")] // one still unscored: the mean of the scored one, with the count
    [InlineData(new[] { -1 }, "pending")] // nothing scored yet
    [InlineData(new int[0], "pending")] // no answers at all
    public void ATrialsScoreIsTheMeanOfItsScoredAnswers(int[] composites, string expected)
        => Assert.Equal(expected, TrialScore.Text(composites
            .Select(composite => new RunAnswer("tr-1", "Ephemeral", TrialStepStatuses.Succeeded, "answer", 1, 0.01m, string.Empty) { Composite = composite < 0 ? null : composite })
            .ToArray()));

    // A run's line puts the cost first, then gives each memory its own score, never a mean across memories, and pending for one not scored yet, so each keeps its place.
    [Theory]
    [InlineData(new[] { 5 }, new[] { 10 }, "Cost: ~$0.007  |  Ephemeral: 4.2  |  Persistent: 8.3")] // both scored
    [InlineData(new[] { 5 }, new[] { -1 }, "Cost: ~$0.007  |  Ephemeral: 4.2  |  Persistent: pending")] // Persistent still running, still shown
    [InlineData(new[] { -1 }, new[] { -1 }, "Cost: ~$0.007  |  Ephemeral: pending  |  Persistent: pending")] // nothing scored yet, both shown
    public void ARunsLineGivesEachMemoryItsOwnScore(int[] ephemeral, int[] persistent, string? expected)
    {
        IReadOnlyCollection<RunAnswer> Answers(int[] composites) => composites
            .Select(composite => new RunAnswer("tr-1", "Ephemeral", TrialStepStatuses.Succeeded, "answer", 1, 0.01m, string.Empty) { Composite = composite < 0 ? null : composite })
            .ToArray();

        var line = TrialScore.Line(0.0029m, 0.0039m, [("Ephemeral", Answers(ephemeral)), ("Persistent", Answers(persistent))]);

        Assert.Equal(expected, TrialScore.LineText(line));
        // One answer each is a value, not an average, so only the cost, summed, carries a caption.
        Assert.Equal(new[] { "total", string.Empty, string.Empty }, line.Select(figure => figure.Caption).ToArray());
        Assert.Equal("average", TrialScore.Line(0m, 0m, [("Ephemeral", Answers([5, 9]))])[1].Caption);
        Assert.Equal(new[] { "answers ~$0.003 · judge ~$0.004", string.Empty }, TrialScore.TrialLine(0.0029m, 0.0039m, Answers([5])).Select(figure => figure.Caption).ToArray());
    }

    // A run groups the trials one press queued, Ephemeral first, newest run first, so History reads in the order things happened.
    [Fact]
    public void ARunIsTheTrialsOneRunPressQueuedEphemeralFirstAndNewestRunFirst()
    {
        var runs = RunTable.Group(
        [
            RunTrial("tr-p", "run-1", MemoryParameter.Persistent, TrialStatuses.Succeeded, 5, 9),
            RunTrial("tr-v", "run-1", MemoryParameter.None, TrialStatuses.Succeeded, 1, 4),
            RunTrial("tr-alone", string.Empty, MemoryParameter.Persistent, TrialStatuses.Succeeded, 20, 22)
        ], Start.AddHours(1));

        Assert.Equal(["tr-alone", "run-1"], runs.Select(run => run.RunId));
        Assert.Equal(["tr-v", "tr-p"], runs[1].Trials.Select(trial => trial.TrialId));
        Assert.Equal(Dog().Name, runs[1].EvaluationName);
        Assert.Equal(1, runs[1].QuestionsPerTrial);
    }

    // A run's status is its least finished trial's, so a run is done only when every trial is.
    [Theory]
    [InlineData(TrialStatuses.Succeeded, TrialStatuses.Running, TrialStatuses.Running)] // one trial still playing: the run is running
    [InlineData(TrialStatuses.Succeeded, TrialStatuses.Queued, TrialStatuses.Queued)] // the next trial waits its turn: the run is queued
    [InlineData(TrialStatuses.Failed, TrialStatuses.Resumed, TrialStatuses.Queued)] // a resumed trial waits like a queued one
    [InlineData(TrialStatuses.Succeeded, TrialStatuses.Failed, TrialStatuses.Failed)] // all finished and one failed: the run failed
    [InlineData(TrialStatuses.StoppedCap, TrialStatuses.Succeeded, TrialStatuses.StoppedCap)] // all finished, one stopped at its cap and none failed
    [InlineData(TrialStatuses.Succeeded, TrialStatuses.Succeeded, TrialStatuses.Succeeded)] // every trial succeeded
    public void ARunStandsAtItsLeastFinishedTrial(string ephemeral, string persistent, string expected)
        => Assert.Equal(expected, RunTable.StatusOf(
        [
            RunTrial("tr-v", "run-1", MemoryParameter.None, ephemeral, 1, 4),
            RunTrial("tr-p", "run-1", MemoryParameter.Persistent, persistent, 5, 9)
        ]));

    // A run's badge comes from its trials by the rule every badge uses, so History and Run agree.
    [Theory]
    [InlineData(TrialStatuses.Queued, new[] { TrialStatuses.Queued }, 1, "QUEUED")] // the first memory queued and the next not written yet: the run waits
    [InlineData(TrialStatuses.Running, new[] { TrialStatuses.Succeeded }, 1, "RUNNING")] // one memory done and the next not yet started: under way, not succeeded
    [InlineData(TrialStatuses.Running, new[] { TrialStatuses.Failed, TrialStatuses.Running }, 0, "FAILED")] // trouble shows ahead of work in flight, as on Deploy
    [InlineData(TrialStatuses.Succeeded, new[] { TrialStatuses.Succeeded, TrialStatuses.Succeeded }, 0, "SUCCEEDED")] // every memory done
    [InlineData(TrialStatuses.Succeeded, new[] { TrialStatuses.Succeeded }, 1, "SUCCEEDED")] // a finished run that played one memory is not waiting on the other
    public void ARunsBadgeIsReadFromItsTrialsByTheSharedRule(string runStatus, string[] trials, int notYetStarted, string word)
        => Assert.Equal(word, eve.Controls.TrialBadges.Word(eve.Controls.TrialBadges.Run(runStatus, trials, notYetStarted)));

    // A pass counts the benchmark's yes over the answers it judged, as the studies do; an answer not yet judged is not counted either way.
    [Fact]
    public void AccuracyCountsOnlyTheAnswersTheBenchmarkJudged()
    {
        RunAnswer Answer(bool? passed) => new("tr", "Persistent", TrialStatuses.Succeeded, "r", null, null, string.Empty) { BenchmarkPassed = passed };

        Assert.Equal((2, 3), BenchmarkAccuracy.Count([Answer(true), Answer(true), Answer(false), Answer(null)]));
    }

    // Each pass is a replicate of the same questions: one question passed in all three passes is 100% of one question, not three of three.
    [Theory]
    [InlineData(new[] { true, true, true }, "100% (1 question, mean of 3 passes)", "± 0.0")] // the Smoke Test's Persistent: one question, three passes that agree
    [InlineData(new[] { true, false, true }, "66.7% (1 question, mean of 3 passes)", "± 57.7")] // passes that disagree average, and spread
    [InlineData(new[] { true }, "100% (1 question)", "")] // one pass says no mean and no spread
    public void AccuracyIsTakenPerPassAndAveragedOverPasses(bool[] passes, string expected, string spread)
    {
        RunAnswer Answer(bool passed) => new("tr", "Persistent", TrialStatuses.Succeeded, "r", null, null, string.Empty) { BenchmarkPassed = passed };

        var accuracy = BenchmarkAccuracy.OverPasses(passes.Select(passed => new[] { Answer(passed) }));

        Assert.Equal(expected, BenchmarkAccuracy.Text(accuracy));
        Assert.Equal(spread, StandardDeviation.Text(accuracy.StandardDeviation));
        Assert.Equal(1, accuracy.Questions);
        Assert.Equal(passes.Length, accuracy.Passes);
    }

    // The gain is points between the two memories' pass means, and pending until both are judged.
    [Fact]
    public void TheGainIsPointsBetweenPassMeans()
    {
        var persistent = new PassAccuracy(100m, 1, 3);
        Assert.Equal("+100 points over Ephemeral", BenchmarkAccuracy.PointsOver(persistent, new PassAccuracy(0m, 1, 3), "Ephemeral"));
        Assert.Equal(string.Empty, BenchmarkAccuracy.PointsOver(persistent, new PassAccuracy(null, 0, 0), "Ephemeral"));
        Assert.Equal("pending", BenchmarkAccuracy.Text(new PassAccuracy(null, 0, 0)));
    }

    // The Analysis box's line is the last memory's points over the first, always saying on how many questions; one memory alone gives its accuracy; nothing judged gives null.
    [Theory]
    [InlineData(100, 0, 1, "Persistent +100 points over Ephemeral, on 1 question")] // both judged, the Smoke Test
    [InlineData(80, 60, 20, "Persistent +20 points over Ephemeral, on 20 questions")] // a larger set
    [InlineData(100, null, 1, "Persistent 100%, on 1 question")] // Ephemeral not judged yet
    [InlineData(null, null, 0, null)] // nothing judged: pending
    public void TheAnalysisLineIsTheRunsMostRelevantFinding(int? persistent, int? ephemeral, int questions, string? finding)
    {
        PassAccuracy Of(int? percent) => percent is { } p ? new PassAccuracy(p, questions, 3) : new PassAccuracy(null, 0, 0);

        Assert.Equal(finding, BenchmarkAccuracy.Finding([("Ephemeral", Of(ephemeral)), ("Persistent", Of(persistent))]));
    }

    // The working shows each answer's points and score, and each memory's score and accuracy as the arithmetic that makes them, the serial run of 2026-11-09 as the case.
    [Fact]
    public void TheWorkingShowsTheArithmeticBehindEveryNumber()
    {
        RunAnswer Judged(bool passed, int accuracy, int depth, int grounded, int concise) => new("tr", "Persistent", TrialStatuses.Succeeded, "r", null, null, string.Empty)
        {
            BenchmarkPassed = passed,
            Composite = accuracy + depth + grounded + concise,
            Criteria = [new(ResponseJudge.Accuracy, accuracy, "a"), new(ResponseJudge.Depth, depth, "d"), new(ResponseJudge.Groundedness, grounded, "g"), new(ResponseJudge.Concision, concise, "c")]
        };
        RunAnswer[][] passes = [[Judged(true, 2, 3, 2, 1)], [Judged(false, 1, 1, 2, 1)], [Judged(false, 1, 1, 2, 1)]];

        var rows = RunWorking.Rows(passes.Select((answers, index) => ("Persistent", index + 1, (IReadOnlyList<RunAnswer>)answers)));

        Assert.Equal(("Persistent", 1, "yes", 8, "6.7"), (rows[0].Memory, rows[0].Pass, rows[0].Verdict, rows[0].Sum, rows[0].Score));
        Assert.Equal(new int?[] { 2, 3, 2, 1 }, rows[0].Criteria);
        Assert.Equal(("no", 5, "4.2"), (rows[1].Verdict, rows[1].Sum, rows[1].Score));
        Assert.Equal("Persistent score: (8 + 5 + 5) / 3 answers = 6 of 12, × 10 / 12 = 5.0", RunWorking.ScoreLine("Persistent", passes.SelectMany(pass => pass)));
        Assert.Equal("Persistent accuracy: pass 1 1 of 1 = 100%, pass 2 0 of 1 = 0%, pass 3 0 of 1 = 0%; (100 + 0 + 0) / 3 passes = 33.3%", RunWorking.AccuracyLine("Persistent", passes));
    }

    // Variability says how often a memory's passes gave different answers, how far their scores spread and how often the benchmark's verdict split.
    [Theory]
    [InlineData(new[] { "The aunt.", "It may have been someone else.", "A chandelier is not jewelry." }, new[] { 8, 5, 5 }, new[] { true, false, false },
        "Persistent: answers differed on 1 of 1 question, 3 different answers in 3 passes; score spread 2.5, standard deviation 1.2; the benchmark's verdict split on 1 of 1 question")] // the serial run of 2026-11-09
    [InlineData(new[] { "7 days.", "7  Days.", "7 days." }, new[] { 10, 10, 10 }, new[] { true, true, true },
        "Persistent: answers differed on 0 of 1 question, 1 different answer in 3 passes; score spread 0.0, standard deviation 0.0; the benchmark's verdict split on 0 of 1 question")] // three passes alike, spacing and case aside
    public void VariabilitySaysHowOftenAndHowFarThePassesDiffer(string[] responses, int[] points, bool[] verdicts, string expected)
    {
        IReadOnlyList<RunAnswer>[] passes = responses.Select((response, index) => (IReadOnlyList<RunAnswer>)new[]
        {
            new RunAnswer("tr", "Persistent", TrialStatuses.Succeeded, response, null, null, string.Empty) { Composite = points[index], BenchmarkPassed = verdicts[index] }
        }).ToArray();

        Assert.Equal(expected, RunVariability.Line("Persistent", passes));
    }

    // One pass has nothing to compare against.
    [Fact]
    public void OnePassHasNoVariability()
        => Assert.Equal("Ephemeral: one pass, nothing to compare", RunVariability.Line("Ephemeral", [[new RunAnswer("tr", "Ephemeral", TrialStatuses.Succeeded, "r", null, null, string.Empty)]]));

    // A memory's mean row: how many answers passed, each criterion's mean, the mean points and the score they make; an unjudged answer counts in none.
    [Fact]
    public void AMemorysMeanRowTakesItsPassesTogether()
    {
        WorkingRow[] rows =
        [
            new("Ephemeral", 1, "no", [0, 0, 3, 2], 5, "4.2"),
            new("Ephemeral", 2, "no", [0, 0, 3, 1], 4, "3.3"),
            new("Ephemeral", 3, "yes", [0, 0, 3, 2], 5, "4.2"),
            new("Ephemeral", 4, ResponseJudge.Unscored, [null, null, null, null], null, ResponseJudge.Unscored)
        ];

        var mean = RunWorking.Mean("Ephemeral", rows);

        Assert.Equal(("1 of 3 yes", "4.67 / 12", "3.9"), (mean.Verdict, mean.Points, mean.Score));
        Assert.Equal(new[] { "0", "0", "3", "1.67" }, mean.Criteria);
    }

    // Scores grouped by memory and pass: each row names its question, and a group's means read on one line.
    [Fact]
    public void ScoreRowsNameTheirQuestionAndAGroupReadsOnOneLine()
    {
        RunAnswer Answer(string trial, int points) => new(trial, "Ephemeral", TrialStatuses.Succeeded, "r", null, null, string.Empty)
        {
            BenchmarkPassed = false,
            Composite = points,
            Criteria = [new(ResponseJudge.Accuracy, 0, "a"), new(ResponseJudge.Depth, 0, "d"), new(ResponseJudge.Groundedness, 3, "g"), new(ResponseJudge.Concision, points - 3, "c")]
        };
        var first = Answer("tr-1", 5);
        var second = Answer("tr-1", 4);
        RunQuestion[] questions =
        [
            new(1, "q-a", "temporal-reasoning", "When?", "May", [first]),
            new(12, "q-b", "multi-session", "How many?", "3", [second])
        ];

        var rows = RunWorking.Rows([("Ephemeral", 1, (IReadOnlyList<RunAnswer>)new[] { first, second })], RunWorking.QuestionLabels(questions));

        Assert.Equal(new[] { "Q001", "Q012" }, rows.Select(row => row.Question));
        Assert.Equal("Score 3.8 · 0 of 2 yes · Points 4.5 / 12 · As Expected 0 · Depth 0 · Groundedness 3 · Concision 1.5",
            RunWorking.MeanLine(RunWorking.Mean("Ephemeral", rows)));
    }

    // Challenges: the five lowest mean scores over the passes of each memory that remembers, ties to fewer passed, the lowest answer shown;
    // Ephemeral is the control and is left out.
    [Fact]
    public void ChallengesAreTheFiveLowestScoresOfAMemoryThatRemembers()
    {
        RunAnswer Answer(string trial, int points, bool passed, string response = "r") => new(trial, "m", TrialStatuses.Succeeded, response, null, null, string.Empty)
        {
            Composite = points,
            BenchmarkPassed = passed,
            JudgmentDetail = "reason " + points.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        RunQuestion Question(int number, params RunAnswer[] answers) => new(number, "q" + number.ToString(System.Globalization.CultureInfo.InvariantCulture), "single-session-user", "P" + number.ToString(System.Globalization.CultureInfo.InvariantCulture), "E", answers);
        RunQuestion[] questions =
        [
            Question(1, Answer("e1", 12, true), Answer("e2", 12, true), Answer("p1", 2, false)),
            Question(2, Answer("e1", 3, false, "low"), Answer("e2", 6, false), Answer("p1", 12, true)),
            Question(3, Answer("e1", 6, true), Answer("e2", 3, false), Answer("p1", 12, true)),
            Question(4, Answer("e1", 5, false), Answer("e2", 4, false), Answer("p1", 12, true)),
            Question(5, Answer("e1", 9, false), Answer("e2", 9, false), Answer("p1", 12, true))
        ];
        IReadOnlyList<RunAnswer> Of(string trial) => questions.SelectMany(question => question.Answers).Where(answer => answer.TrialId == trial).ToArray();
        (string, int, IReadOnlyList<RunAnswer>)[] passes = [("Persistent", 1, Of("e1")), ("Persistent", 2, Of("e2")), ("Ephemeral", 1, Of("p1"))];

        var worst = WorstOffenders.Of(questions, passes);

        // Q002, Q003 and Q004 all mean 4.5 of 12; Q002 and Q004 passed none, Q003 one, so Q003 is third; Ephemeral's Q001 is not a challenge.
        Assert.Equal(new[] { "Persistent Q002", "Persistent Q004", "Persistent Q003", "Persistent Q005", "Persistent Q001" },
            worst.Select(offender => offender.Memory + " " + offender.Label));
        Assert.Equal((3.8, 0, 2, "low", "reason 3"), (worst[0].Score, worst[0].Passed, worst[0].Judged, worst[0].Response, worst[0].Judgment));
        Assert.Equal((1, 2.5), (worst[0].LowestPass, worst[0].LowestScore));
        Assert.Equal("pass 1 2.5 · pass 2 5.0 · SD 1.8", WorstOffenders.PassScoresLine(worst[0]));
        // A contested question is never a worst offender, so the next-lowest takes its place.
        Assert.Equal("Persistent Q004", WorstOffenders.Of(questions, passes, leaveOut: ["q2"]).Select(offender => offender.Memory + " " + offender.Label).First());
    }

    // Every question has its result for every memory that answered it, so each question can show it; the worst responses are the lowest of these.
    [Fact]
    public void EveryQuestionHasItsResultForEachMemory()
    {
        RunAnswer Answer(string trial, int points) => new(trial, "m", TrialStatuses.Succeeded, "r", null, null, string.Empty) { Composite = points, BenchmarkPassed = points > 6 };
        RunQuestion[] questions =
        [
            new(1, "q1", "t", "P1", "E", [Answer("e1", 3), Answer("p1", 12)]),
            new(2, "q2", "t", "P2", "E", [Answer("e1", 9), Answer("p1", 6)])
        ];
        (string, int, IReadOnlyList<RunAnswer>)[] passes =
        [
            ("Ephemeral", 1, questions.Select(question => question.Answers[0]).ToArray()),
            ("Persistent", 1, questions.Select(question => question.Answers[1]).ToArray())
        ];

        var results = WorstOffenders.Results(questions, passes);

        Assert.Equal(new[] { "Ephemeral Q001 2.5", "Ephemeral Q002 7.5", "Persistent Q001 10.0", "Persistent Q002 5.0" },
            results.Select(result => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{result.Memory} {result.Label} {result.Score:0.0}")));
    }

    // A saved report is named issuer first with no date added, so a folder sorts every report together, then by evaluation, then by run.
    [Theory]
    [InlineData("run", "LongMemEvalOracle-ABTest-Set1v1-2026111019", "eve Results Report - LongMemEvalOracle-ABTest-Set1v1-2026111019 - run-a17d8ee9a33f")] // a run's report
    [InlineData("evaluation", "LongMemEvalOracle-ABTest-Set1v1-2026111019", "eve Results Report - LongMemEvalOracle-ABTest-Set1v1-2026111019 - evaluation")] // an evaluation's report
    [InlineData("run", "A/B: test?", "eve Results Report - A-B- test- - run-a17d8ee9a33f")] // characters Windows refuses in a name
    public void ASavedReportIsNamedIssuerFirst(string level, string name, string expected)
    {
        var report = new ResultsReport
        {
            Level = level,
            Evaluation = new ReportEvaluation { Name = name },
            Runs = level == BuildReport.RunLevel ? [new ReportRun { RunId = "run-a17d8ee9a33f" }] : [new ReportRun { RunId = "run-1" }, new ReportRun { RunId = "run-2" }]
        };

        Assert.Equal(expected, BuildReport.FileName(report));
    }

    // The judge's two lines read back as the challenge's headline and its fix; any other shape keeps the whole reply as the fix.
    [Theory]
    [InlineData("Challenge: Recall misses dated events across sessions\nFix: Q004 and Q036 ask which came first.", "Recall misses dated events across sessions", "Q004 and Q036 ask which came first.")] // the two lines asked for
    [InlineData("**Challenge**: Packed memory drops the newest update\n**Fix**: Q012 got the old value.", "Packed memory drops the newest update", "Q012 got the old value.")] // bold labels
    [InlineData("Challenge: Recall drops the turn that holds the fact\nProblem: Q005 and Q002 lost the marked turn.\n\nFix: Rank turns naming the asked thing higher.\nAlso: nothing\nEvidence: Q005\nChain:\n✗ Packed: road bike turn left out.",
        "Recall drops the turn that holds the fact", "Problem: Q005 and Q002 lost the marked turn.\nFix: Rank turns naming the asked thing higher.\nAlso: nothing")] // Problem, Fix and Also kept with their labels, up to Evidence
    [InlineData("The answers all refuse.", "", "The answers all refuse.")] // a reply in another shape
    public void AChallengeReadsAsItsHeadlineAndItsFix(string reply, string headline, string fix)
        => Assert.Equal((headline, fix), ChallengeAssessment.Parse(reply));

    // The devil's advocate's three lines read back as a verdict, its reason and the turns it rests on; any other shape keeps the reply as its reason.
    [Theory]
    [InlineData("Verdict: inferred\nBecause: He decides to upgrade the pedals but never says it was done.\nTurns: S2 T1 \"I decided to upgrade my road bike's pedals\"", "inferred", "He decides to upgrade the pedals but never says it was done.", "S2 T1 \"I decided to upgrade my road bike's pedals\"")] // the three lines asked for
    [InlineData("**Verdict**: Stated.\n**Because**: Session 1 says it.\n**Turns**: none", "stated", "Session 1 says it.", "")] // bold labels, a full stop, no turns
    [InlineData("The history is about bikes.", "", "The history is about bikes.", "")] // a reply in another shape
    public void TheDevilsAdvocateReadsAsAVerdictAReasonAndItsTurns(string reply, string verdict, string because, string turns)
        => Assert.Equal(new DevilsAdvocateVerdict("Q005", verdict, because, turns), DevilsAdvocate.Parse("Q005", reply));

    // The haystack goes to the devil's advocate with each session's turns numbered, so its reply can name them.
    // A question with nothing wrong says so plainly, and each other verdict says what it doubts.
    [Theory]
    [InlineData("stated", "sound:")]          // the history states it: nothing wrong
    [InlineData("inferred", "doubtful:")]     // only inferred
    [InlineData("unsupported", "unsound:")]   // not supported
    [InlineData("", "unclear:")]              // no verdict read
    public void TheDevilsAdvocateSaysPlainlyWhenAQuestionIsSound(string verdict, string opens)
        => Assert.StartsWith(opens, DevilsAdvocate.Summary(verdict), StringComparison.Ordinal);

    // Devil's Advocate is given every session with its turns numbered, so it can cite the turn the expected answer rests on.
    [Fact]
    public void TheDevilsAdvocateNumbersEverySessionsTurns()
        => Assert.Equal("Question: Which bike?\nExpected answer: road bike\n\nSession 1:\nT1 User: a\nT2 Assistant: b\n",
            DevilsAdvocate.BuildPrompt("Which bike?", "road bike", [["User: a", "Assistant: b"]]).Replace("\r", string.Empty, StringComparison.Ordinal));

    // The judge's everyday explanation reads back on its own, apart from the headline and the fix, and is empty for a reply from before it was asked.
    [Theory]
    [InlineData("Challenge: Recall drops the key turn\nPlain: eve had heard about the road bike. When asked, she was handed\nother bike talk instead.\nProblem: Q005 lost the turn.\nFix: x\nEvidence: Q005",
        "eve had heard about the road bike. When asked, she was handed other bike talk instead.")] // two lines, joined, stopping at Problem
    [InlineData("Challenge: Recall drops the key turn\nProblem: Q005 lost the turn.\nFix: x", "")] // kept before Plain was asked for
    public void AChallengesPlainWordsReadOnTheirOwn(string reply, string plain)
    {
        Assert.Equal(plain, ChallengeAssessment.Plain(reply));
        Assert.Equal("Problem: Q005 lost the turn.\nFix: x", ChallengeAssessment.Parse(reply).Fix);
    }

    // The judge names its evidence question and writes that question's chain, each line a mark, a stage and what it found, a stage of its own included.
    [Fact]
    public void TheJudgeWritesTheChainOfItsEvidenceQuestion()
    {
        string reply = "Challenge: Graph lands after the question is asked\nFix: Q002 broke in the graph.\nAlso: check the pause.\nEvidence: Q002\nChain:\n" +
            "✓ In the history: session 1 says 5 tomato plants.\n✗ In the graph: the node landed 40 s after the question.\n? Dates: not checked.";

        var (label, links) = ChallengeAssessment.Chain(reply);

        Assert.Equal("Q002", label);
        Assert.Equal("✓ In the history: session 1 says 5 tomato plants.\n✗ In the graph: the node landed 40 s after the question.\n? Dates: not checked.", EvidenceChain.Lines(links));
        Assert.Equal(("Graph lands after the question is asked", "Q002 broke in the graph.\nAlso: check the pause."), ChallengeAssessment.Parse(reply));
    }

    // A challenge kept before the judge wrote its own chain reads as no label and no links, so the app's trace stands in.
    [Fact]
    public void AChallengeWithoutTheJudgesChainHasNone()
    {
        var (label, links) = ChallengeAssessment.Chain("Challenge: x\nFix: y\nAlso: z");

        Assert.Equal((string.Empty, 0), (label, links.Count));
    }

    // The judge reads each lowest answer under its label, with what Eve was given cut to a bounded length that the prompt states.
    [Fact]
    public void AChallengesPromptCarriesEachAnswerAndCutsWhatEveWasGiven()
    {
        var result = new QuestionResult("Persistent", "Q004", "q4", "temporal-reasoning", "Which came first?", "The tomatoes", 1.7, 0, 3, "I can't tell.", "accuracy 0: no answer",
            2, 0.8, [1.7, 0.8, 2.5], [1, 2, 3], 4, new string('g', ChallengeAssessment.GivenLength + 10));

        string prompt = ChallengeAssessment.BuildPrompt([result], [[new ChainLink(EvidenceChain.GraphStage, false, "no node carries it")]]);

        Assert.Contains("Q004 · Persistent · temporal-reasoning · score 1.7 of 10 · the benchmark's judge passed 0 of 3", prompt, StringComparison.Ordinal);
        Assert.Contains("Expected answer: The tomatoes", prompt, StringComparison.Ordinal);
        Assert.Contains("[the first 6,000 of 6,010 characters]", prompt, StringComparison.Ordinal);
    }

    // The chain follows the expected answer from the turn the benchmark marks to the answer, and the first broken link is where it was lost.
    [Theory]
    [InlineData(true, "", "I can't tell.", "✓ ✓ ✗ ✗ ✗")] // recorded in the transcript, lost before the graph
    [InlineData(false, "", "I can't tell.", "✓ ? ? ✗ ✗")] // the trial's memory not read: transcript and graph unchecked
    [InlineData(true, "you said: I just started Disney+ last week, finally.", "Disney+.", "✓ ✓ ✗ ✓ ✓")] // the marked turn packed and answered, though the graph holds no node for it
    [InlineData(true, "User started Disney+ in May", "Disney+.", "✓ ✓ ✗ ✗ ✓")] // the answer's words packed from another turn, the marked turn missing
    public void TheChainFollowsTheAnswerToWhereItWasLost(bool memoryRead, string given, string response, string marks)
    {
        var result = new QuestionResult("Persistent", "Q004", "q4", "temporal-reasoning", "Which streaming service did I start using most recently?", "Disney+", 1.7, 0, 3,
            response, "accuracy 0", 3, 0.8, [2.5, 1.7, 0.8], [1, 2, 3], 4, given);
        EvidenceTurn[] evidence = [new(2, 3, "user", "I just started Disney+ last week, finally.")];
        var memory = new TrialMemory([new TrialMemoryTurn("t-23", "I just started Disney+ last week, finally.", "Nice.")], [new TrialGraphPart("t-23", TrialMemory.UserAuthor, "rich", "watches", "netflix")]);

        var links = EvidenceChain.Follow(result, evidence, memoryRead ? memory : null);

        Assert.Equal(marks, string.Join(" ", links.Select(link => link.Mark)));
        Assert.Equal(new[] { EvidenceChain.HistoryStage, EvidenceChain.TranscriptStage, EvidenceChain.GraphStage, EvidenceChain.PackedStage, EvidenceChain.AnswerStage }, links.Select(link => link.Stage));
    }

    // With the question's time known, a turn or a node that landed only after it held too late for recall, which is a timing problem, not a missing fact.
    [Theory]
    [InlineData(-60, -50, "✓ ✓ ✓ ✗ ✗", "landed before")] // turn and node both landed before the question was asked
    [InlineData(30, 40, "✓ ✗ ✗ ✗ ✗", "none landed before")] // both landed after: memory arrived too late
    [InlineData(-60, 40, "✓ ✓ ✗ ✗ ✗", "0 of the 1 landed before")] // the turn was in time, its node was not
    public void TheChainSaysWhenMemoryLandedTooLateForTheQuestion(int turnSeconds, int nodeSeconds, string marks, string detail)
    {
        var asked = new DateTimeOffset(2026, 11, 11, 20, 0, 0, TimeSpan.Zero);
        var result = new QuestionResult("Persistent", "Q004", "q4", "temporal-reasoning", "Which streaming service did I start using most recently?", "Disney+", 1.7, 0, 3,
            "I can't tell.", "accuracy 0", 3, 0.8, [2.5, 1.7, 0.8], [1, 2, 3], 4, string.Empty);
        EvidenceTurn[] evidence = [new(2, 3, "user", "I just started Disney+ last week, finally.")];
        var memory = new TrialMemory(
            [new TrialMemoryTurn("t-23", "I just started Disney+ last week, finally.", "Nice.") { Captured = asked.AddSeconds(turnSeconds - 5), Landed = asked.AddSeconds(turnSeconds) }],
            [new TrialGraphPart("t-23", TrialMemory.UserAuthor, "disney", string.Empty, string.Empty) { Landed = asked.AddSeconds(nodeSeconds) }]);

        var links = EvidenceChain.Follow(result, evidence, memory, asked);

        Assert.Equal(marks, string.Join(" ", links.Select(link => link.Mark)));
        Assert.Contains(detail, string.Join(" | ", links.Select(link => link.Detail)), StringComparison.Ordinal);
    }

    // A node carrying the answer's words that another turn made does not hold the graph link, since it says nothing of the marked turn's fact;
    // found 2026-11-12, when run 4's "road bike" nouns from another turn read as the marked turn's graph.
    [Fact]
    public void ANodeAnotherTurnMadeDoesNotHoldTheGraph()
    {
        var result = new QuestionResult("Persistent", "Q005", "q5", "temporal-reasoning", "Which bike did I fix or service the past weekend?", "road bike", 2.5, 0, 3,
            "I can't confirm it.", "accuracy 0", 3, 0.8, [2.5], [3], 4, string.Empty);
        EvidenceTurn[] evidence = [new(2, 1, "user", "I spent Saturday servicing my road bike.")];
        var memory = new TrialMemory(
            [new TrialMemoryTurn("t-21", "I spent Saturday servicing my road bike.", "Nice."), new TrialMemoryTurn("t-30", "My road bike needs new tires someday.", "Okay.")],
            [new TrialGraphPart("t-21", TrialMemory.UserAuthor, "saturday", string.Empty, string.Empty), new TrialGraphPart("t-30", TrialMemory.UserAuthor, "road bike", string.Empty, string.Empty)]);

        var graph = EvidenceChain.Follow(result, evidence, memory)[2];

        Assert.False(graph.Held);
        Assert.Contains("No node or edge the marked turns made carries", graph.Detail, StringComparison.Ordinal);
    }

    // A run's challenge is kept whole, the instruction, prompt and reply with it, so it is read back the same and the ask can be repeated;
    // anything that is not a kept challenge reads as none.
    [Fact]
    public void AKeptChallengeReadsBackWhole()
    {
        var record = new ChallengeRecord("Recall misses dated events", "Q004 broke in the graph.", "claude-sonnet-5-5", ["Q004", "Q028"], "the instruction", "the prompt", "Challenge: Recall misses dated events\nFix: Q004 broke in the graph.");

        Assert.Equal(record.Reply, ChallengeAssessment.Read(ChallengeAssessment.Json(record))!.Reply);
        Assert.Equal(new[] { "Q004", "Q028" }, ChallengeAssessment.Read(ChallengeAssessment.Json(record))!.Evidence);
        Assert.Null(ChallengeAssessment.Read("not json"));
    }

    // The challenge copies as Markdown that reads on its own: the run, the headline, the fix, what the judge read, and the evidence with its chain.
    [Fact]
    public void AChallengeCopiesAsMarkdownThatReadsOnItsOwn()
    {
        var record = new ChallengeRecord("Recall packs the wrong turns", "Q004 lost Disney+.", "claude-sonnet-5-5", ["Q004", "Q028"], "i", "p", "r");

        string text = ChallengeAssessment.ShareText("run-1", "LongMemEvalOracle-MegaSmokeTest-2026111120", record, "Evidence: Q004 · Persistent", "✗ In the answer: no Disney+");

        Assert.StartsWith("# Challenge · LongMemEvalOracle-MegaSmokeTest-2026111120 · run-1\n\n**Recall packs the wrong turns**\n\nQ004 lost Disney+.\n", text.Replace("\r", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("Read by claude-sonnet-5-5 from Q004, Q028", text, StringComparison.Ordinal);
        Assert.Contains("✗ In the answer: no Disney+", text, StringComparison.Ordinal);
    }

    // A challenge is kept in Reports under its own Level, so the run reports the dissertation draws on are never mistaken for it.
    [Fact]
    public void AChallengeIsKeptUnderItsOwnLevel()
    {
        var records = ReportsTable.Records("report-1", ChallengeAssessment.Level, "tc-1", "run-1", BuildReport.FormVersion, DateTimeOffset.UnixEpoch, "Alex", "1.2026.1111.1843", "{}");

        var record = Assert.Single(records);
        Assert.Equal(("report-1", "challenge", "tc-1", "run-1", 1, 1), (record.ReportId, record.Level, record.EvaluationId, record.RunId, record.Part, record.Parts));
        Assert.False(ReportsTable.Holds([new ReportRow("report-1", ChallengeAssessment.Level, "tc-1", "run-1", BuildReport.FormVersion, DateTimeOffset.UnixEpoch, "Alex", "b", 1)], "run-1"));
    }

    // An answer the marked turns never say, as $300 saved from $500 and $200, is worked out at answer time, so the graph link is unchecked, not broken.
    [Fact]
    public void AWorkedOutAnswerLeavesTheGraphUnchecked()
    {
        var result = new QuestionResult("Persistent", "Q003", "q3", "multi-session", "How much did I save?", "$300", 8.3, 3, 3, "You saved $300.", "j", 1, 8.3, [8.3], [1], 3, "x");
        EvidenceTurn[] evidence = [new(1, 1, "user", "I got the heels at the outlet for $200."), new(2, 1, "user", "They originally retailed for $500.")];

        Assert.Null(EvidenceChain.Follow(result, evidence, TrialMemory.Empty)[2].Held);
    }

    // An answer is said when each of its letter-and-digit runs is a whole word of the text, whatever the punctuation and bold around it.
    [Theory]
    [InlineData("The website was **Mindful.org**.", "Mindful.org.", true)] // bold and a trailing stop
    [InlineData("Current Date: 2023/05/28 (Sun) 21:42", "8", false)] // a digit inside a timestamp
    [InlineData("You saved $300 on them.", "$300", true)] // a figure with its symbol
    [InlineData("I can't tell which bike.", "road bike", false)] // part of the answer only
    public void AnAnswerIsSaidWordForWord(string text, string expected, bool said)
        => Assert.Equal(said, EvidenceChain.Says(text, expected));

    // The answer's words are runs of letters and digits, so "Disney+" is looked for as "disney", as a node would name it.
    [Theory]
    [InlineData("Disney+", "disney")] // a symbol dropped
    [InlineData("in a shoe rack in my closet", "shoe rack closet")] // short words dropped
    public void AnAnswersWordsAreItsLettersAndDigits(string expected, string words)
        => Assert.Equal(words, string.Join(" ", EvidenceChain.AnswerWords(expected)));

    // With no turn marked as holding the answer, as for an abstention, the history and the transcript cannot be checked.
    [Fact]
    public void AQuestionWithNoMarkedTurnLeavesTheHistoryUnchecked()
    {
        var result = new QuestionResult("Persistent", "Q009", "q9", "single-session-user", "P", "E", 2.0, 0, 3, "r", "j", 1, 2.0, [2.0], [1], 9, string.Empty);

        var links = EvidenceChain.Follow(result, [], TrialMemory.Empty);

        Assert.Equal(new bool?[] { null, null }, links.Take(2).Select(link => link.Held));
        Assert.Equal("Recall packed nothing.", links[3].Detail);
    }

    // Before anything is judged each line says pending rather than a number.
    [Fact]
    public void TheWorkingSaysPendingBeforeAnyJudgment()
    {
        Assert.Equal("Ephemeral score: pending", RunWorking.ScoreLine("Ephemeral", []));
        Assert.Equal("Ephemeral accuracy: pending", RunWorking.AccuracyLine("Ephemeral", [[]]));
    }

    // When accuracy ties, the finding is the gap in scores, so Persistent scoring below Ephemeral is said rather than "+0 points".
    [Fact]
    public void ATieInAccuracyFindsTheGapInScores()
        => Assert.Equal("Persistent scored 2.5 below Ephemeral, both 0% accurate, on 1 question",
            BenchmarkAccuracy.Finding([("Ephemeral", new PassAccuracy(0m, 1, 3)), ("Persistent", new PassAccuracy(0m, 1, 3))], [3.9, 1.4]));

    // A turn of the history finds the row it was loaded as by its words, a user line as the prompt and an assistant line as the response, spacing aside.
    [Theory]
    [InlineData(true, "The play I attended was  The Glass Menagerie.", "t-5")] // the user's words, extra space and all
    [InlineData(false, "It is a classic play.", "t-5")] // the assistant's reply to them
    [InlineData(true, "A line this trial never loaded.", null)] // not loaded
    [InlineData(true, "What play did I attend?", "t-6")] // the question, stored after its date line
    public void AHistoryTurnFindsTheRowItWasLoadedAs(bool isUser, string text, string? transcriptId)
    {
        var memory = new TrialMemory([
            new TrialMemoryTurn("t-5", "The play I attended was The Glass Menagerie.", "It is a classic play."),
            new TrialMemoryTurn("t-6", "Current date: 2023/05/30 (Tue) 03:57\n\nWhat play did I attend?", "The Glass Menagerie.")], []);

        Assert.Equal(transcriptId, memory.TranscriptIdFor(isUser, text));
    }

    // A turn shows only the pieces its own side made, nodes before edges, each once.
    [Fact]
    public void ATurnShowsTheGraphPiecesItsSideMade()
    {
        var memory = new TrialMemory([], [
            new TrialGraphPart("t-5", "User", "play", "", ""),
            new TrialGraphPart("t-5", "User", "glass", "", ""),
            new TrialGraphPart("t-5", "User", "i", "attended", "play"),
            new TrialGraphPart("t-5", "User", "play", "", ""),
            new TrialGraphPart("t-5", "Eve", "classic", "", ""),
            new TrialGraphPart("t-9", "User", "emily", "", "")
        ]);

        Assert.Equal("Nodes (2): glass, play\nEdges (1): i → attended → play", TrialMemory.Line(memory.PartsOf("t-5", TrialMemory.UserAuthor)));
        Assert.Equal("This turn made no nodes or edges.", TrialMemory.Line(memory.PartsOf("t-1", TrialMemory.UserAuthor)));
    }

    // An expanded line lights the graph's names its own turn made and the names its words hold, whole words only; the rest stay dark.
    [Fact]
    public void AnExpandedLineLightsItsOwnNodesAndTheNamesItSpeaksOf()
    {
        TrialGraphPart[] graph =
        [
            new("t1", "User", "tips", "", ""),
            new("t1", "User", "mindfulness", "", ""),
            new("t1", "User", "tasks", "", ""),
            new("t1", "User", "tips", "incorporating", "mindfulness")
        ];
        IReadOnlyList<TrialGraphPart> own = [new("t1", "User", "tasks", "", "")];

        var lit = GraphSketch.NamesIn(graph, [("Here are some tips for being more mindful", (IReadOnlyList<TrialGraphPart>)[]), ("anything", own)]);

        // "tips" is in the Assistant's words; "mindful" is not the whole word "mindfulness"; "tasks" is the other line's own node.
        Assert.Equal(new[] { "tasks", "tips" }, lit.Order(StringComparer.Ordinal));
    }

    // A turn's sketch places every node once, an edge's ends included, inside the box, and joins each edge to its two nodes.
    [Fact]
    public void ATurnsSketchPlacesEachNodeOnceAndJoinsItsEdges()
    {
        var layout = GraphSketch.Layout([
            new TrialGraphPart("t", "User", "emily", "", ""),
            new TrialGraphPart("t", "User", "emily", "aspiring", "actress"),
            new TrialGraphPart("t", "User", "theater", "", "")
        ], 300, 120);

        Assert.Equal(new[] { "emily", "actress", "theater" }, layout.Nodes.Select(node => node.Name));
        Assert.All(layout.Nodes, node => Assert.True(node.X is >= 0 and <= 300 && node.Y is >= 0 and <= 120));
        Assert.Equal(("emily", "aspiring", "actress"), (layout.Edges[0].From.Name, layout.Edges[0].Type, layout.Edges[0].To.Name));
    }

    // A question's wait is its own: the second question reads the second wait; a question with no wait played says what the wait does.
    [Fact]
    public void AQuestionsWaitReadsItsOwnWaitStep()
    {
        var start = new DateTimeOffset(2026, 11, 10, 16, 22, 0, TimeSpan.Zero);
        TrialStepRow Wait(int number, double seconds) => new() { TrialId = "tr-1", StepNumber = number, Kind = "waitUntilRecorded", Status = TrialStepStatuses.Succeeded, StartedAt = start, EndedAt = start.AddSeconds(seconds), RecordedAt = start.AddSeconds(seconds) };
        TrialStepRow[] rows = [Wait(2, 34), Wait(6, 12.5)];

        Assert.Equal("Wait until recorded: 12.5 s until the loaded history was in memory", TrialLines.WaitLine(rows, 2));
        Assert.Equal("Wait until recorded: the question waits until the loaded history is in memory", TrialLines.WaitLine(rows, 3));
        Assert.Equal("Wait until recorded: the question waits until the loaded history is in memory, then pauses 5 s", TrialLines.WaitLine(rows, 3, 5));
        TrialStepRow paused = new() { TrialId = "tr-1", StepNumber = 3, Kind = "wait", Status = TrialStepStatuses.Succeeded, StartedAt = start, EndedAt = start.AddSeconds(5), RecordedAt = start.AddSeconds(5) };
        Assert.Equal("Wait until recorded: 34.0 s until the loaded history was in memory; then paused 5 s", TrialLines.WaitLine([.. rows, paused], 1));
    }

    // A trial's steps read in the order played, each with how long it took, its latest attempt only, and its status while it has not ended.
    [Fact]
    public void ATrialsStepsReadInOrderWithTheirTimes()
    {
        var start = new DateTimeOffset(2026, 11, 10, 16, 22, 0, TimeSpan.Zero);
        TrialStepRow[] rows =
        [
            new() { TrialId = "tr-1", StepNumber = 2, Kind = "waitUntilRecorded", Status = TrialStepStatuses.Succeeded, StartedAt = start.AddSeconds(2), EndedAt = start.AddSeconds(36), RecordedAt = start.AddSeconds(36) },
            new() { TrialId = "tr-1", StepNumber = 1, Kind = "loadHistory", Status = TrialStepStatuses.Succeeded, StartedAt = start, EndedAt = start.AddSeconds(1.2), RecordedAt = start.AddSeconds(1.2) },
            new() { TrialId = "tr-1", StepNumber = 3, Kind = "question", Status = TrialStepStatuses.Started, StartedAt = start.AddSeconds(36), RecordedAt = start.AddSeconds(36) }
        ];

        Assert.Equal("Load history 1.2 s · Wait until recorded 34.0 s · Question started", TrialLines.StepsLine(rows));
    }

    // A step that had nothing to do, as Ephemeral's load and wait, reads skipped, not 0.0 s, and keeps its note to say why.
    [Fact]
    public void AStepWithNothingToDoReadsSkipped()
    {
        var start = new DateTimeOffset(2026, 11, 10, 16, 23, 0, TimeSpan.Zero);
        TrialStepRow skipped = new() { TrialId = "tr-e", StepNumber = 2, Kind = "waitUntilRecorded", Status = TrialStepStatuses.Succeeded, StartedAt = start, EndedAt = start, RecordedAt = start,
            StagesJson = "{\"note\":\"Ephemeral reads no memory, so there was nothing to wait for\"}" };

        Assert.Equal("Wait until recorded skipped", TrialLines.StepsLine([skipped]));
        Assert.Equal("Ephemeral reads no memory, so there was nothing to wait for", TrialLines.SkippedNote(skipped));
        Assert.Null(TrialLines.SkippedNote(skipped with { StagesJson = "{\"turnId\":\"t-1\",\"recorded\":true}" }));
    }

    // Conversation puts each benchmark turn on its side, as Chat does, by the mark the turn's line starts with.
    [Theory]
    [InlineData("User: Hey John!", true, "Hey John!")] // the user's side
    [InlineData("Assistant: You need to practice a little first.", false, "You need to practice a little first.")] // the assistant's side
    [InlineData("Prompt (the question): What did John suggest?", true, "What did John suggest?")] // the question asked is the user's
    [InlineData("no mark", true, "no mark")] // a line with no mark stays whole, on the user's side
    public void ConversationPutsEachTurnOnItsSide(string line, bool isUser, string said)
        => Assert.Equal((isUser, said), ConversationLine.Split(line));

    // Lines pair as Eve keeps them: a user line with the reply after it, an opening assistant line alone, a user line with no reply alone.
    [Fact]
    public void ConversationLinesPairAsEveKeepsThem()
    {
        var pairs = ConversationLine.Pairs([(false, "Hey Evan"), (true, "Hey Sam"), (false, "Where'd you go?"), (true, "Rockies"), (true, "check it out"), (false, "Amazing")]);

        Assert.Equal("_|Hey Evan, Hey Sam|Where'd you go?, Rockies|_, check it out|Amazing",
            string.Join(", ", pairs.Select(pair => $"{pair.User ?? "_"}|{pair.Assistant ?? "_"}")));
    }

    // A LoCoMo question names its conversation's two people; another benchmark's names nobody.
    [Theory]
    [InlineData("conv-49_q043", "Evan", "Sam")] // the painting question: Evan speaks as the user, Sam as the assistant
    [InlineData("conv-47_q148", "James", "John")] // the FIFA question
    [InlineData("gpt4_e414231f", null, null)] // LongMemEval: no names
    public void ALoCoMoQuestionNamesItsSpeakers(string questionId, string? user, string? assistant)
    {
        var named = LoCoMoConversion.SpeakersOf(questionId);
        Assert.Equal((user, assistant), (named?.User, named?.Assistant));
    }

    // A turn counts as packed when its opening, spacing evened, is in the prompt the run gave Eve.
    [Theory]
    [InlineData("My friend got me into it and gave me some advice", "Past turns:\n- My friend got me  into it and gave me some advice, and I was hooked", true)] // in the packed prompt, spacing aside
    [InlineData("The painting is mine", "Past turns:\n- My friend got me into it", false)] // not in it
    [InlineData("anything", "", false)] // nothing packed
    public void ATurnIsMarkedPackedWhenThePromptHoldsIt(string said, string packedPrompt, bool packed)
        => Assert.Equal(packed, ConversationLine.Packed(said, packedPrompt));

    // A turn is cut at each place the searched word occurs, case aside, so the word alone can be marked.
    [Theory]
    [InlineData("I tried Painting and painting.", "painting", "I tried |[Painting]| and |[painting]|.")] // every occurrence, either case
    [InlineData("no match here", "painting", "no match here")] // no occurrence: the whole text, unmarked
    [InlineData("painting", "painting", "[painting]")] // the whole text is the word
    [InlineData("anything", "", "anything")] // no word searched
    public void ASearchedWordIsCutOutOfItsTurn(string text, string word, string expected)
        => Assert.Equal(expected, string.Join("|", HistorySearch.Pieces(text, word).Select(piece => piece.Match ? $"[{piece.Piece}]" : piece.Piece)));

    // A word looked for in a question's history is found in a turn whatever its case, and a blank word finds nothing.
    // The two sides are Prompt and Response on every page, a named person's name beside.
    [Theory]
    [InlineData(true, "John", "Prompt (John)")] // a named first speaker
    [InlineData(false, "Maria", "Response (Maria)")] // a named second speaker
    [InlineData(true, null, "Prompt")] // LongMemEval's unnamed user
    [InlineData(false, "", "Response")] // LongMemEval's unnamed assistant
    public void ANamedSpeakerIsPromptOrResponse(bool isUser, string? name, string expected)
        => Assert.Equal(expected, ConversationSpeaker.Label(isUser, name));

    // History's search finds a whole word whatever its case and says how many turns hold it.
    [Fact]
    public void ASearchFindsAWordInATurnWhateverItsCase()
    {
        Assert.True(HistorySearch.Holds("User: I went to a play at the local community Theater.", "theater"));
        Assert.False(HistorySearch.Holds("User: The play was The Glass Menagerie.", "theater"));
        Assert.False(HistorySearch.Holds("anything", " "));
        Assert.Equal("1 turn holds \"gamepad\"", HistorySearch.MatchesLine(1, "gamepad"));
        Assert.Equal("3 turns hold \"gamepad\"", HistorySearch.MatchesLine(3, "gamepad"));
    }

    // Runs, Run and Question say matched, missed or not judged from the benchmark's own yes or no, and tally a run over its judged answers.
    [Theory]
    [InlineData(new[] { 1, 0, 1 }, "Benchmark Score: 67%")] // a mix
    [InlineData(new[] { 1, -1 }, "Benchmark Score: 100%")] // an answer not yet judged is left out of the count
    [InlineData(new[] { -1 }, "not judged")] // nothing judged yet
    public void ARunTalliesItsMatchedAnswers(int[] passed, string expected)
    {
        RunAnswer Answer(int yes) => new("t-1", "Persistent", "Succeeded", "said", null, null, string.Empty) { BenchmarkPassed = yes < 0 ? null : yes == 1 };

        Assert.Equal(expected, RunReview.Tally(passed.Select(Answer)));
        Assert.Equal(new[] { "matched", "missed", "not judged" }, new bool?[] { true, false, null }.Select(RunReview.Outcome));
    }

    // A question judged with Partial Credit says it beside its Benchmark Score, as Maria's Spain without England does.
    [Fact]
    public void AQuestionsTallySaysItsPartialCredit()
        => Assert.Equal("Benchmark Score: 0% · Partial Credit: 50%", RunReview.Tally([new RunAnswer("t-1", "Persistent", "Succeeded", "Spain.", null, null, string.Empty)
        {
            BenchmarkPassed = false,
            Partial = new PartialCredit(0.5m, ["England"], [])
        }]));

    // A packed prompt reads one part to a line, the bold marks gone.
    [Fact]
    public void APackedPromptReadsOnePartToALine()
    {
        var lines = RunReview.PackedLines("Current Date: 2024/01/11 (Thu) 21:37\n\nHow did Evan get into painting? | **when**: 2024-01-11 21:37 | **2023-10-06 20:57, you said**: Thanks, Sam! | **eve said**: Wow, Evan");

        Assert.Equal(new[] { "Current Date: 2024/01/11 (Thu) 21:37", "How did Evan get into painting?", "when: 2024-01-11 21:37", "2023-10-06 20:57, you said: Thanks, Sam!", "eve said: Wow, Evan" }, lines);
    }

    // Copy All on Run carries the question, what was expected and each answer in full with its verdict, judgment, tokens and packed prompt;
    // an answer with no history read and no packed prompt carries neither line.
    [Fact]
    public void CopyAllCarriesTheQuestionAndEveryAnswerInFull()
    {
        var packed = new RunAnswer("trial-a", "Persistent", "Succeeded", "**Spain** and France", 2.1, 0.01m, "")
        {
            BenchmarkPassed = true,
            Judgment = "Score 9/10",
            JudgmentDetail = "accuracy 3",
            PackedPrompt = "Which countries? | **2023-10-06 20:57, you said**: Spain"
        };
        var bare = new RunAnswer("trial-b", "Ephemeral", "Succeeded", "I don't know", 1.0, 0.01m, "") { BenchmarkPassed = false };
        var question = new RunQuestion(1, "q1", "multi-session", "What European countries has Maria been to?", "Spain, France", [packed, bare]);

        string text = RunReview.CopyText(question, answer => answer.TrialId == "trial-a" ? "312 of 9,840 tokens packed, 3% of full context" : string.Empty);

        Assert.StartsWith("Question 1: What European countries has Maria been to?\nExpected: Spain, France\n", text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("Response (Persistent): Spain and France", text, StringComparison.Ordinal);
        Assert.Contains("Judgment: Score 9/10", text, StringComparison.Ordinal);
        Assert.Contains("Tokens: 312 of 9,840 tokens packed, 3% of full context", text, StringComparison.Ordinal);
        Assert.Contains("2023-10-06 20:57, you said: Spain", text, StringComparison.Ordinal);
        Assert.Contains("Response (Ephemeral): I don't know", text, StringComparison.Ordinal);
        Assert.Single(text.ReplaceLineEndings("\n").Split('\n'), line => line.StartsWith("Tokens:", StringComparison.Ordinal));
        Assert.Single(text.ReplaceLineEndings("\n").Split('\n'), line => line == "Packed prompt:");
    }

    // Transcripts' box is already labelled Packed Prompt, so the saved report's own heading is not shown twice; a text without it is kept whole.
    [Theory]
    [InlineData("Packed Prompt\nwhich dog?\n\nSelection #1", "which dog?\n\nSelection #1")] // the saved report, heading first
    [InlineData("Packed Prompt about dogs", "Packed Prompt about dogs")] // the words alone, not a heading line
    public void A_saved_packed_prompt_is_shown_without_its_heading(string saved, string shown)
        => Assert.Equal(shown, eve.Data.PackedPromptReport.WithoutHeading(saved));

    // A v8 packed prompt's table is drawn a row to a line, headed as the rows of a v7 prompt were.
    [Fact]
    public void A_packed_prompts_table_is_drawn_a_row_to_a_line()
        => Assert.Equal(
            "Ask\n**when**: 2024-01-11 21:37\n**2023-10-06 20:57, you said**: Thanks, Sam!\n**2023-10-06 20:57, eve said**: Wow, Evan",
            RunReview.PackedMarkdown("Ask\n\n**when**: 2024-01-11 21:37\n\n| When | Who | Said |\n| --- | --- | --- |\n| 2023-10-06 20:57 | you | Thanks, Sam! |\n| 2023-10-06 20:57 | eve | Wow, Evan |"));

    // In Chat the recalled turns are drawn as a table of their own, so the lines above it stop at the table; an older prompt keeps every line.
    [Theory]
    [InlineData("Ask\n\n**when**: 2024-01-11 21:37\n\n| When | Who | Said |\n| --- | --- | --- |\n| 2023-10-06 20:57 | you | Thanks, Sam! |", "Ask\n**when**: 2024-01-11 21:37", 1)] // a v8 prompt with its table
    [InlineData("Ask | **when**: 2024-01-11 21:37 | **2023-10-06 20:57, you said**: Thanks, Sam!", "Ask\n**when**: 2024-01-11 21:37\n**2023-10-06 20:57, you said**: Thanks, Sam!", 0)] // a v7 prompt, no table
    public void A_packed_prompts_head_stops_where_its_table_starts(string packed, string head, int rows)
    {
        Assert.Equal(head, RunReview.PackedHeadMarkdown(packed));
        Assert.Equal(rows, PackedTable.Rows(packed).Count);
    }

    // A packed prompt drawn as Markdown keeps its bold marks, one part to a line.
    [Fact]
    public void APackedPromptDrawnAsMarkdownKeepsItsBold()
        => Assert.Equal(
            "How did Evan get into painting?\n**when**: 2024-01-11 21:37\n**2023-10-06 20:57, you said**: Thanks, Sam!\n**eve said**: Wow, Evan",
            RunReview.PackedMarkdown("How did Evan get into painting? | **when**: 2024-01-11 21:37 | **2023-10-06 20:57, you said**: Thanks, Sam! | **eve said**: Wow, Evan"));

    // Each turn's recall score, found by when it was recorded: a turn ranked and left out shows its similarity, a packed one PACKED, and the pair
    // packed only before another, a TURN BEFORE.
    [Theory]
    [InlineData(1, "0.470")]          // ranked by meaning and not packed: the similarity alone
    [InlineData(2, "TURN BEFORE · 0.390")] // packed as the pair before exchange 3, with its own similarity
    [InlineData(3, "PACKED · 0.812")] // recalled and packed, with the score that packed it
    [InlineData(4, "")]               // never ranked: no score
    public void EachTurnShowsItsRecallScore(int exchange, string expected)
    {
        var session = new DateTimeOffset(2023, 5, 18, 13, 47, 0, TimeSpan.Zero);
        string At(int number) => TurnScore.TimeOf(session, number).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        string recall = $$"""
            {"similarCandidates":[{"turnId":"one","dateTime":"{{At(1)}}","similarity":0.47},{"turnId":"two","dateTime":"{{At(2)}}","similarity":0.39},
              {"turnId":"three","dateTime":"{{At(3)}}","similarity":0.812}],
             "packedTurns":[{"turnId":"two","dateTime":"{{At(2)}}","packScore":"","packReason":"{{PrecedingPairs.Reason("three")}}"},
              {"turnId":"three","dateTime":"{{At(3)}}","packScore":"0.812","packReason":"its meaning is close"}]}
            """;

        var scores = TurnScore.Read(recall);

        Assert.Equal(expected, scores.TryGetValue(TurnScore.TimeOf(session, exchange), out var score) ? score.BadgeText : string.Empty);
    }

    // A turn packed in its own right and again as the turn before the next keeps its own PACKED score, whichever entry comes last.
    [Fact]
    public void ATurnPackedAndAlsoATurnBeforeReadsAsPacked()
    {
        var session = new DateTimeOffset(2023, 5, 18, 13, 47, 0, TimeSpan.Zero);
        string At(int number) => TurnScore.TimeOf(session, number).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        string recall = $$"""
            {"similarCandidates":[{"turnId":"two","dateTime":"{{At(2)}}","similarity":0.5}],
             "packedTurns":[{"turnId":"two","dateTime":"{{At(2)}}","packScore":"0.500","packReason":"its meaning is close"},
              {"turnId":"two","dateTime":"{{At(2)}}","packScore":"","packReason":"{{PrecedingPairs.Reason("three")}}"},
              {"turnId":"three","dateTime":"{{At(3)}}","packScore":"0.812","packReason":"its meaning is close"}]}
            """;

        Assert.Equal("PACKED · 0.500", TurnScore.Read(recall)[TurnScore.TimeOf(session, 2)].BadgeText);
        Assert.Equal("PACKED · 0.0386", TurnScore.Read(recall.Replace("\"packScore\":\"0.812\"", "\"packScore\":\"0.812\",\"wordSum\":0.0386", StringComparison.Ordinal))[TurnScore.TimeOf(session, 3)].BadgeText);
    }

    // Run lists the turns fnPack cut in the order it ranked them, each with its ranking when fnPack sent its words and none from an older fnPack.
    [Fact]
    public void CutTurnsKeepTheirOrderAndRanking()
    {
        string recall = """
            {"similarityThreshold":0.5,
             "cutTurns":[{"turnId":"spain","dateTime":"t1","terms":[{"word":"european","similarity":1.0,"match":"Location>Within","weight":0.7}],"hits":1,"coverage":0.7},
              {"turnId":"old","dateTime":"t2"}]}
            """;

        var cut = TurnScore.CutInOrder(recall);

        Assert.Equal(["spain", "old"], cut.Select(pair => pair.Turn.TurnId));
        Assert.Equal(1, cut[0].Ranking!.Hits);
        Assert.Null(cut[1].Ranking);
    }

    // Run says why nothing was packed: Enrich's failed step and error from the trial's stages, or nothing when Enrich did not fail.
    [Theory]
    [InlineData("""{"turn":{"enrich":{"error":"timed out","failedStep":"fnPack"}}}""", "fnPack: timed out")] // a named step failed
    [InlineData("""{"turn":{"enrich":{"error":"timed out"}}}""", "timed out")]                           // a failure with no step named
    [InlineData("""{"turn":{"enrich":{"recall":{}}}}""", "")]                                              // Enrich succeeded
    [InlineData("not json", "")]                                                                         // stages that cannot be read
    [InlineData("", "")]                                                                                 // no stages at all
    public void RunReadsWhyEnrichFailed(string stages, string expected)
        => Assert.Equal(expected, RunTable.EnrichErrorOf(stages));

    // Run badges each packed turn in the order the packed prompt holds them: the turn before as TURN BEFORE with its similarity, the recalled one as PACKED.
    [Fact]
    public void EachPackedTurnIsScoredInPackedOrder()
    {
        string recall = $$"""
            {"similarCandidates":[{"turnId":"two","dateTime":"t2","similarity":0.39}],
             "packedTurns":[{"turnId":"two","dateTime":"t2","packScore":"","packReason":"{{PrecedingPairs.Reason("three")}}"},
              {"turnId":"three","dateTime":"t3","packScore":"0.812","packReason":"its meaning is close"}]}
            """;

        Assert.Equal(new[] { "TURN BEFORE · 0.390", "PACKED · 0.812" }, TurnScore.InPackedOrder(recall).Select(score => score.BadgeText));
    }

    // A packed turn carries how fnPack ranked it: each word's score, Coverage of the words over the bar, and its sentence score; an older record none.
    [Fact]
    public void EachPackedTurnCarriesItsRanking()
    {
        string recall = """
            {"similarityThreshold":0.5,
             "packedTurns":[{"turnId":"one","dateTime":"t1","packScore":"1.000","packReason":"its meaning is close","hits":1,"sentenceSimilarity":0.405,"coverage":0.72,
               "terms":[{"word":"european","similarity":0.312,"match":"Location>Sentence"},{"word":"maria","similarity":1.0,"match":"Noun>Noun"}]},
              {"turnId":"two","dateTime":"t2","packScore":"0.700","packReason":"its meaning is close"}]}
            """;

        var scores = TurnScore.InPackedOrder(recall);

        Assert.Equal("Score By Word: maria 1.000, european 0.312 · Coverage: 1 of 2 · Score By Sentence: 0.405", scores[0].Ranking!.Text);
        Assert.Null(scores[1].Ranking);
    }

    // A turn ranked by its Word Sum shows each word's score times its weight, the word that adds most first, then the Word Sum.
    [Fact]
    public void A_turn_ranked_by_word_sum_shows_each_weight()
    {
        string recall = """
            {"similarityThreshold":0.3,
             "packedTurns":[{"turnId":"spain","dateTime":"t1","packScore":"1.000","packReason":"its meaning is close","wordSum":1.0538,
               "terms":[{"word":"maria","similarity":0.2866,"match":"Noun>Noun","share":78.03,"weight":0.012816},
                        {"word":"european","similarity":1.0,"match":"Location>Within","share":0.96,"weight":1.041667}]}]}
            """;

        Assert.Equal("Score By Word: european 1.000 × 1.0417, maria 0.287 × 0.0128 · Word Sum: 1.054", TurnScore.InPackedOrder(recall)[0].Ranking!.Text);
    }

    // A turn's recall tree draws the word that added most to its Word Sum thickest and first, the rest in proportion, with what each met.
    [Fact]
    public void A_recall_tree_draws_the_word_that_added_most_thickest()
    {
        var ranking = new PackRanking(
            [new TermScore("maria", 0.2866, "Noun>Noun") { Share = 78.03, Weight = 0.012816 },
             new TermScore("european", 1.0, "Location>Within") { Share = 0.96, Weight = 1.041667, Matched = "england" }], 1, 0, null, 0.3) { WordSum = 1.0538 };

        var branches = RecallTreeLayout.Branches(ranking);

        Assert.Equal(["european", "maria"], branches.Select(branch => branch.Word));
        Assert.Equal((RecallTreeLayout.Thickest, true, "Within 1.000", "england"), (branches[0].Thickness, branches[0].Leads, branches[0].Match, branches[0].MatchDetail));
        Assert.Equal(1.02, branches[1].Thickness);
        Assert.Equal("0.96% of turns · ×1.042", branches[0].WordDetail);
    }

    // Coverage counts a word at the bar as a hit and one under it not.
    [Theory]
    [InlineData(0.5, true)] // at the bar
    [InlineData(0.499, false)] // just under
    public void CoverageCountsAWordAtTheBar(double similarity, bool hit)
        => Assert.Equal(hit, new PackRanking([], 0, 1, null, 0.5).IsHit(new TermScore("maria", similarity, "Noun>Noun")));

    // On Runs only the newest run and any still playing start expanded; a pressed heading flips its run.
    [Theory]
    [InlineData(true, "succeeded", false, true)] // the newest run starts expanded
    [InlineData(false, "succeeded", false, false)] // an older finished run starts collapsed
    [InlineData(false, "running", false, true)] // an older run still playing stays expanded
    [InlineData(false, "succeeded", true, true)] // an older run pressed expands
    [InlineData(true, "succeeded", true, false)] // the newest pressed collapses
    public void OnlyTheNewestRunStartsExpanded(bool newest, string status, bool pressed, bool expanded)
        => Assert.Equal(expanded, RunReview.Expanded(newest, status, pressed));

    // Evaluation checks one run at a time, the newest until another is chosen, and forgets a choice that is no longer listed.
    [Theory]
    [InlineData("run-2,run-1", null, "run-2")] // nothing chosen: the newest
    [InlineData("run-2,run-1", "run-1", "run-1")] // an older run chosen stays checked
    [InlineData("run-2,run-1", "run-0", "run-2")] // a chosen run since deleted falls back to the newest
    [InlineData("", "run-1", null)] // no runs: nothing checked
    public void EvaluationChecksOneRunTheNewestByDefault(string newestFirst, string? chosen, string? expected)
        => Assert.Equal(expected, RunReview.CheckedRunId(newestFirst.Split(',', StringSplitOptions.RemoveEmptyEntries), chosen));

    // Elapsed counts from a run's first step, so a day in the queue is not a day of play, and a run with no step yet reads its queued time.
    [Fact]
    public void ARunsElapsedCountsFromItsFirstStep()
    {
        var queued = new DateTimeOffset(2026, 11, 22, 8, 46, 0, TimeSpan.Zero);
        var firstStep = new DateTimeOffset(2026, 11, 23, 10, 25, 0, TimeSpan.Zero);
        var now = firstStep.AddMinutes(3);
        var run = new RunSummary("run-1", "LoCoMo", "tc-1", "Alex", queued, null, now - queued, TrialStatuses.Running, 1, [new TrialRow { TrialId = "tr-1" }]);

        Assert.Equal(TimeSpan.FromMinutes(3), RunTable.PlayingElapsed(run, [new TrialStepRow { TrialId = "tr-1", StepNumber = 1, StartedAt = firstStep }], now));
        Assert.Equal(now - queued, RunTable.PlayingElapsed(run, [], now));
        // An earlier run's step, read with the evaluation's, does not move this run's start back: Run 3 read 52 hours from Run 1's first step.
        Assert.Equal(TimeSpan.FromMinutes(3), RunTable.PlayingElapsed(run, [new TrialStepRow { TrialId = "tr-0", StepNumber = 1, StartedAt = queued.AddDays(-1) }, new TrialStepRow { TrialId = "tr-1", StepNumber = 1, StartedAt = firstStep }], now));
    }

    // A playing run says each step in words, with how long it has gone on or how long the next has been waited for.
    [Theory]
    [InlineData("question", """{"benchmark":{"questionId":"conv-41_q026"}}""", false, "", "Asking conv-41_q026 · step 4 · 0:00:12")] // a question under way names its question
    [InlineData("loadHistory", "", false, "", "Loading history · step 4 · 0:00:12")] // a step with no question
    [InlineData("judge", """{"benchmark":{"questionId":"conv-41_q026"}}""", true, "", "Judging conv-41_q026 done · step 4 · 0:00:12 waiting for the next step")] // finished, the next not begun
    [InlineData("question", "", true, "Data Explorer did not answer", "Asking failed · step 4 · Data Explorer did not answer")] // a step that failed says why
    public void APlayingRunSaysWhatEachStepIsDoing(string kind, string stages, bool finished, string error, string expected)
    {
        var at = new DateTimeOffset(2026, 11, 23, 10, 25, 0, TimeSpan.Zero);
        var step = new TrialStepRow { TrialId = "tr-1", StepNumber = 4, Kind = kind, StagesJson = stages, StartedAt = at, EndedAt = finished ? at : null, Error = error };
        Assert.Equal(expected, RunTable.StepLine(step, at.AddSeconds(12)));
    }

    // A failed read of the runs says when they were last read, so a run shown as running is not taken for one that still is.
    [Fact]
    public void AFailedReadOfTheRunsSaysWhenTheyWereLastRead()
    {
        var at = new DateTimeOffset(2026, 11, 22, 8, 47, 0, TimeSpan.Zero);
        Assert.Equal($"The runs of LoCoMo have not been read since {DisplayClock.Clock(at)}, so their status may be out of date: No such host is known.",
            RunReview.UnreadLine("LoCoMo", at, "No such host is known."));
        Assert.Equal("The runs of LoCoMo could not be read: No such host is known.", RunReview.UnreadLine("LoCoMo", null, "No such host is known."));
    }

    // Runs heads each run with its models and then its status at the right, each under a name that says what it is.
    [Fact]
    public void RunsHeadEachRunWithItsModelsThenItsStatus()
    {
        Assert.Equal("Models: Sonnet 5.5 answers · Sonnet 5.5 judges | Status: Succeeded", RunReview.ModelsAndStatus("Models: Sonnet 5.5 answers · Sonnet 5.5 judges", "succeeded"));
        Assert.Equal("Status: Running", RunReview.ModelsAndStatus(string.Empty, "running"));
        Assert.Equal("Models: Sonnet 5.5 answers · Haiku 5.5 judges", RunReview.Models("claude-sonnet-5-5", "claude-haiku-5-5"));
        Assert.Equal(string.Empty, RunReview.Models(string.Empty, string.Empty));
    }

    // Run puts the memory and whether it matched beside the average under the criteria, and the judge's own line too while there is no score.
    [Theory]
    [InlineData(false, 6, "Score 5.0", "Persistent · missed")] // scored: the average row carries the score
    [InlineData(null, null, "Judging…", "Persistent · not judged · Judging…")] // the judge has not reached it
    public void RunPutsTheVerdictBesideTheAverage(bool? passed, int? composite, string judgment, string expected)
        => Assert.Equal(expected, RunReview.Verdict("Persistent", passed, composite, judgment));

    // History and Run read their runs the first time, then again only while something still plays and the last read is old enough.
    [Theory]
    [InlineData(false, false, "succeeded", 0, true)] // never read
    [InlineData(true, false, "succeeded", 60, false)] // finished: read once
    [InlineData(true, false, "queued", 60, true)] // a run still queued, its last read old
    [InlineData(true, false, "running", 2, false)] // still running but just read
    [InlineData(true, true, "succeeded", 60, true)] // the runs finished but a trial on the card has not
    public void RunsAreReadAgainOnlyWhileOneIsPlaying(bool known, bool anyTrialUnfinished, string status, int secondsSinceRead, bool expected)
        => Assert.Equal(expected, RunReview.ReadAgain(known, anyTrialUnfinished, [status], TimeSpan.FromSeconds(secondsSinceRead)));

    // Run leads with the questions that missed, then those not yet judged, then those all matched, each in question order.
    [Fact]
    public void ARunListsItsMissesFirst()
    {
        RunQuestion Question(int number, params bool?[] passed) => new(number, $"q{number}", "single-session-user", "asked", "expected",
            passed.Select(yes => new RunAnswer("t-1", "Persistent", "Succeeded", "said", null, null, string.Empty) { BenchmarkPassed = yes }).ToArray());

        var ordered = RunReview.MissesFirst([Question(1, true), Question(2, (bool?)null), Question(3, true, false), Question(4, false)]);

        Assert.Equal(new[] { 3, 4, 2, 1 }, ordered.Select(question => question.Number));
    }

    // The filter keeps only the sessions a word is in, and counts the turns that hold it; a blank word keeps none and counts none.
    [Theory]
    [InlineData("gamepad", 2, true, false)] // two turns in session 1, none in session 2
    [InlineData("GAMEPAD", 2, true, false)] // case aside
    [InlineData(" ", 0, false, false)] // a blank word filters nothing in
    public void TheFilterKeepsTheSessionsAWordIsIn(string word, int turns, bool firstKept, bool secondKept)
    {
        EvaluationBox Turn(string said) => new("turn", "Turn", said, []);
        EvaluationBox Session(params EvaluationBox[] said) => new("session", "Session", string.Empty, [new EvaluationBox("conversation", "Conversation", string.Empty, said)]);
        var first = Session(Turn("User: Practice with a gamepad first."), Turn("Assistant: A gamepad and timing, got it."), Turn("User: Then FIFA."));
        var second = Session(Turn("User: The dogs ran on the Katy Trail."));
        var question = new EvaluationBox("question", "Question", string.Empty, [first, second]);

        Assert.Equal(turns, HistorySearch.Matching(question, word));
        Assert.Equal((firstKept, secondKept), (HistorySearch.InSession(first, word), HistorySearch.InSession(second, word)));
    }

    // A pressed node or verb finds the turn that made it, by a node's name, an edge's verb or either end, in any case; nothing for a blank or a stranger.
    [Fact]
    public void APressedGraphPieceFindsTheTurnThatMadeIt()
    {
        TrialGraphPart[] parts = [new("t-9", "User", "classes", "improve", "skills"), new("t-9", "User", "crucible", "", "")];

        Assert.True(HistorySearch.Made(parts, "Crucible"));
        Assert.True(HistorySearch.Made(parts, "improve"));
        Assert.True(HistorySearch.Made(parts, "skills"));
        Assert.False(HistorySearch.Made(parts, "theater"));
        Assert.False(HistorySearch.Made(parts, " "));
    }

    // Eve's memories rank among the published results by accuracy, each row naming its model and that model's index; an unjudged memory is left out.
    [Fact]
    public void EveRanksAmongThePublishedResultsByAccuracy()
    {
        var rows = AccuracyRanking.Rank(
            [("Persistent", new PassAccuracy(100m, 1, 3)), ("Ephemeral", new PassAccuracy(0m, 1, 3)), ("Transcript", new PassAccuracy(null, 0, 0))],
            "claude-sonnet-5-5", "oracle");

        Assert.Equal(("Persistent", "Claude Sonnet 5.5", (int?)56, "oracle", (int?)1), (rows[0].Name, rows[0].Model, rows[0].ModelIndex, rows[0].Setting, rows[0].Questions));
        Assert.Equal("Ephemeral", rows[^1].Name);
        Assert.Equal(PublishedResults.All.Count(result => result.Benchmark == "LongMemEval") + 2, rows.Count);
        Assert.Equal(rows.Select(row => row.Accuracy).OrderByDescending(accuracy => accuracy), rows.Select(row => row.Accuracy));
        Assert.Contains(rows, row => row.Model == "GPT-4o" && row.ModelIndex == 8 && !row.IsEve);
        Assert.Contains(rows, row => row.Name == "Long-context reading · Wu et al.");
        Assert.Contains(rows, row => row.Name == "Zep");
    }

    // A run is ranked only among the published results on the benchmark its set belongs to, and says so where none are held.
    [Theory]
    [InlineData("oracle", "LongMemEval", true)]   // LongMemEval's studies
    [InlineData("locomo", "LoCoMo", true)]        // the Mem0 paper's LoCoMo scores
    [InlineData("beam-100k", "BEAM", false)]      // none held yet
    public void ARunIsRankedOnlyAmongItsOwnBenchmarksResults(string setting, string benchmark, bool held)
    {
        var rows = AccuracyRanking.Rank([("Persistent", new PassAccuracy(50m, 1, 1))], "claude-sonnet-5-5", setting);

        Assert.Equal(benchmark, PublishedResults.BenchmarkOf(setting));
        Assert.Equal(PublishedResults.All.Count(result => result.Benchmark == benchmark) + 1, rows.Count);
        Assert.Equal(held, !AccuracyRanking.Standing(rows).StartsWith("no published results", StringComparison.Ordinal));
    }

    // On equal accuracy Eve's row comes first, so she is never hidden below a study she tied.
    [Fact]
    public void OnATieEvesRowIsFirst()
    {
        var rows = AccuracyRanking.Rank([("Persistent", new PassAccuracy(87.0m, 500, 1))], "claude-sonnet-5-5", "oracle");
        int eve = rows.ToList().FindIndex(row => row.IsEve);

        Assert.Equal(87.0m, rows[eve + 1].Accuracy);
    }

    // The comparison's line says where Eve's higher row ranked, a rank and not a pick of runs.
    [Fact]
    public void TheComparisonSaysWhereEveRanked()
    {
        RankedResult[] rows =
        [
            new("Long-context reading", "GPT-4o", 8, PublishedResults.Oracle, 500, 92.4m, false),
            new("Persistent", "Claude Sonnet 5.5", 56, "oracle", 48, 60.4m, true)
        ];

        Assert.Equal("Persistent ranked 2nd of 2; the best, Long-context reading, 92.4%", AccuracyRanking.Standing(rows));
        Assert.Equal("eve not ranked", AccuracyRanking.Standing([rows[0]]));
    }

    // With both spreads known, the comparison says whether Eve's gap to the best study clears two standard deviations of the two combined.
    [Theory]
    [InlineData(60.4, "; 32 points below it, beyond two standard deviations (10.3 points)")] // far below: the gap clears the bar
    [InlineData(90.0, "; 2.4 points below it, within two standard deviations (10.3 points)")] // close below: inside the bar, no difference claimed
    [InlineData(99.0, "; 6.6 points above it, within two standard deviations (10.3 points)")] // above but inside the bar: Eve first, still no claim
    public void TheComparisonSaysWhetherTheGapClearsTwoStandardDeviations(double eveAccuracy, string margin)
    {
        var best = new RankedResult("Long-context reading", "GPT-4o", 8, PublishedResults.Oracle, 500, 92.4m, false) { StandardDeviation = 1.2m };
        var eve = new RankedResult("Persistent", "Claude Sonnet 5.5", 56, "oracle", 48, (decimal)eveAccuracy, true) { StandardDeviation = 5.0m };

        Assert.Equal(margin, AccuracyRanking.Margin(eve, best));
        Assert.EndsWith(margin, AccuracyRanking.Standing(new[] { eve, best }.OrderByDescending(row => row.Accuracy).ToArray()), StringComparison.Ordinal);
    }

    // Ranked against the studies, Eve's spread is her question sampling and her passes' spread combined, so a small set cannot claim a narrow win.
    [Theory]
    [InlineData(60.0, 50, 4.0, 8.0)] // 50 questions (sampling 6.9) and passes that spread 4.0
    [InlineData(60.0, 50, null, 6.9)] // one pass: the sampling alone
    [InlineData(100.0, 1, null, null)] // the Smoke Test: one question is too few for any spread, so no verdict
    [InlineData(90.0, 40, null, null)] // four wrong expected: still under five of each
    public void EvesSpreadAgainstTheStudiesCountsHerQuestionSample(double percent, int questions, double? passSpread, double? expected)
        => Assert.Equal(expected is { } value ? (decimal?)Math.Round((decimal)value, 1) : null, AccuracyRanking.EveAgainstStudies(new PassAccuracy((decimal)percent, questions, 3) { StandardDeviation = passSpread is { } spread ? (decimal)spread : null }));

    // The Ranking page's verdict on each study: the gap, the two-standard-deviation bar and what it says, or no bar where Eve's spread is unknown.
    [Theory]
    [InlineData(5.0, "below, beyond two standard deviations", 10.3)] // Eve's spread known: 32 points clears a 10.3 bar
    [InlineData(null, "too few questions to say", null)] // too few questions for Eve's spread: no verdict made up
    public void RankingSaysWhetherEachStudysGapClearsTheBar(double? eveSpread, string verdict, double? bar)
    {
        RankedResult[] rows =
        [
            new("Long-context reading", "GPT-4o", 8, PublishedResults.Oracle, 500, 92.4m, false) { StandardDeviation = 1.2m },
            new("Persistent", "Claude Sonnet 5.5", 56, "oracle", 48, 60.4m, true) { StandardDeviation = eveSpread is { } spread ? (decimal)spread : null }
        ];

        var said = Assert.Single(AccuracyRanking.Verdicts(rows));

        Assert.Equal((-32.0m, verdict, (int?)13), (said.Gap, said.Verdict, said.QuestionsNeeded));
        Assert.Equal(bar is { } value ? (decimal?)Math.Round((decimal)value, 1) : null, said.Bar);
    }

    // How many questions a gap needs before it can clear two standard deviations, or none where the study's own spread fills the bar.
    [Theory]
    [InlineData(70.0, 75.0, 1.2, 437)] // a 5-point gap against a large study: about 440 questions
    [InlineData(70.0, 71.0, 1.2, null)] // a 1-point gap: the study's spread alone fills the bar
    [InlineData(0.0, 72.9, 1.1, null)] // Eve right on none: the binomial spread does not hold, so no count is given
    public void RankingSaysHowManyQuestionsAGapNeeds(double eve, double study, double studySpread, int? expected)
        => Assert.Equal(expected, AccuracyRanking.QuestionsNeeded((decimal)eve, (decimal)study, (decimal)studySpread));

    // A spread is taken over n - 1 and needs two values; a study's comes from its accuracy and n, and is unknown where n is not published.
    [Theory]
    [InlineData(new[] { 2.5, 5.0 }, 1.8)] // two pass scores
    [InlineData(new[] { 100.0, 0.0, 0.0 }, 57.7)] // three pass accuracies, one passed
    [InlineData(new[] { 4.0 }, null)] // one value has no spread
    public void ASpreadIsTakenOverTheSample(double[] values, double? expected)
        => Assert.Equal(expected is { } value ? (decimal?)Math.Round((decimal)value, 1) : null, StandardDeviation.Rounded(StandardDeviation.OfSample(values)));

    // A study's spread is worked from its accuracy and its number of questions, so it compares with the benchmark's published figures.
    [Theory]
    [InlineData(87.0, 500, 1.5)] // Wu et al.'s Oracle on all 500 questions
    [InlineData(84.23, null, null)] // a study that gives no n has no spread
    public void AStudysSpreadComesFromItsAccuracyAndN(double accuracy, int? questions, double? expected)
        => Assert.Equal(expected is { } value ? (decimal?)Math.Round((decimal)value, 1) : null, StandardDeviation.Rounded(StandardDeviation.OfPublishedAccuracy((decimal)accuracy, questions)));

    // Ordinals take st, nd and rd, except 11th to 13th.
    [Theory]
    [InlineData(1, "1st")] // st
    [InlineData(2, "2nd")] // nd
    [InlineData(3, "3rd")] // rd
    [InlineData(8, "8th")] // th
    [InlineData(12, "12th")] // the teens take th
    [InlineData(22, "22nd")] // past the teens, nd again
    public void AnOrdinalTakesItsSuffix(int number, string expected)
        => Assert.Equal(expected, AccuracyRanking.Ordinal(number));

    // The line under a ranked row's name carries its model, the model's index, its setting and n, leaving out what is not known.
    [Theory]
    [InlineData(8, 500, "GPT-4o · index 8 · Oracle · n = 500")] // everything known
    [InlineData(null, null, "GPT-4o · Oracle")] // no index and no n
    public void ARankedRowSaysItsModelSettingAndN(int? index, int? n, string detail)
        => Assert.Equal(detail, AccuracyRanking.Detail(new RankedResult("Long-context reading", "GPT-4o", index, PublishedResults.Oracle, n, 87.0m, false)));

    // The note on why the passes differ is read as standard bullets, header and sentence apart; a note written before bullets reads as none, and is shown as it was.
    [Theory]
    [InlineData("* **Persistent hedges**: Passes 2 and 3 decline to link the aunt to the jewelry.\n* **Ephemeral holds**: All three passes say there is no record.", 2)] // two bullets
    [InlineData("Ephemeral's three passes are essentially identical.", 0)] // an older prose note
    public void TheNoteIsReadAsStandardBullets(string note, int count)
    {
        var bullets = RunNote.Bullets(note);

        Assert.Equal(count, bullets.Count);
        if (count > 0)
            Assert.Equal(("Persistent hedges", "Passes 2 and 3 decline to link the aunt to the jewelry."), bullets[0]);
    }

    // A Claude model id reads as its name; any other id is shown as it is.
    [Theory]
    [InlineData("claude-sonnet-5-5", "Claude Sonnet 5.5")] // the run's model
    [InlineData("claude-haiku-5-5", "Claude Haiku 5.5")] // another family
    [InlineData("gpt-4o", "gpt-4o")] // not a Claude id
    public void AModelIdReadsAsItsName(string id, string name)
        => Assert.Equal(name, AccuracyRanking.ModelName(id));

    // A parent's badge names each state beneath it with its count when they differ, and the one word they share when they do not.
    [Theory]
    [InlineData(TrialStatuses.Running, new[] { TrialStatuses.Succeeded, TrialStatuses.Running }, 0, "RUNNING: 1 · SUCCEEDED: 1")] // mixed: busiest first, each counted
    [InlineData(TrialStatuses.Running, new[] { TrialStatuses.Succeeded }, 1, "QUEUED: 1 · SUCCEEDED: 1")] // a memory not yet written counts as queued
    [InlineData(TrialStatuses.Succeeded, new[] { TrialStatuses.Succeeded, TrialStatuses.Succeeded }, 0, "SUCCEEDED")] // all alike: one word, no count
    public void AParentsBadgeCountsEachStateBeneathIt(string runStatus, string[] trials, int notYetStarted, string text)
        => Assert.Equal(text, eve.Controls.TrialBadges.RunText(runStatus, trials, notYetStarted));

    // A finished run lasts from its first start to its last end, and one still going lasts until now.
    [Fact]
    public void AFinishedRunLastsFromItsFirstStartToItsLastEndAndAnUnfinishedOneUntilNow()
    {
        var finished = RunTable.Group(
        [
            RunTrial("tr-v", "run-1", MemoryParameter.None, TrialStatuses.Succeeded, 1, 4),
            RunTrial("tr-p", "run-1", MemoryParameter.Persistent, TrialStatuses.Succeeded, 5, 9)
        ], Start.AddHours(1)).Single();
        var unfinished = RunTable.Group(
        [
            RunTrial("tr-v", "run-2", MemoryParameter.None, TrialStatuses.Succeeded, 1, 4),
            RunTrial("tr-p", "run-2", MemoryParameter.Persistent, TrialStatuses.Running, 5, null)
        ], Start.AddMinutes(30)).Single();

        Assert.Equal(Start.AddMinutes(9), finished.EndedAt);
        Assert.Equal(TimeSpan.FromMinutes(8), finished.Duration);
        Assert.Null(unfinished.EndedAt);
        Assert.Equal(TimeSpan.FromMinutes(29), unfinished.Duration);
    }

    // A run's questions carry the expected answer and each trial's last attempt in memory order, so answers compare side by side.
    [Fact]
    public void ARunsQuestionsCarryTheExpectedAnswerAndEachTrialsLastAttemptInMemoryOrder()
    {
        var run = RunTable.Group(
        [
            RunTrial("tr-v", "run-1", MemoryParameter.None, TrialStatuses.Succeeded, 1, 4),
            RunTrial("tr-p", "run-1", MemoryParameter.Persistent, TrialStatuses.Succeeded, 5, 9)
        ], Start.AddHours(1)).Single();

        var questions = RunTable.Questions(run,
        [
            RunStep("tr-p", 1, 1, EvaluationStepKind.LoadHistory, "q-1", string.Empty, 5),
            RunStep("tr-p", 3, 1, EvaluationStepKind.Question, "q-1", "I don't know.", 6),
            RunStep("tr-p", 3, 2, EvaluationStepKind.Question, "q-1", "In March.", 7),
            RunStep("tr-v", 3, 1, EvaluationStepKind.Question, "q-1", "I can't recall that.", 2)
        ]);

        var question = Assert.Single(questions);
        Assert.Equal(("q-1", "temporal-reasoning", "In March"), (question.QuestionId, question.QuestionType, question.ExpectedAnswer));
        Assert.Equal(new[] { "Ephemeral", "Persistent" }, question.Answers.Select(answer => answer.MemoryLabel));
        Assert.Equal(["I can't recall that.", "In March."], question.Answers.Select(answer => answer.Response));
        Assert.Equal(12d, question.Answers[0].Seconds);
    }

    // Each trial's answer carries that trial's judgment, the composite first and then each criterion; an answer not judged reads Unscored, with why on hover.
    [Fact]
    public void ARunsAnswersCarryEachTrialsJudgmentOfThem()
    {
        var run = RunTable.Group(
        [
            RunTrial("tr-v", "run-1", MemoryParameter.None, TrialStatuses.Succeeded, 1, 4),
            RunTrial("tr-p", "run-1", MemoryParameter.Persistent, TrialStatuses.Succeeded, 5, 9)
        ], Start.AddHours(1)).Single();
        string Judged(string trialId, bool read)
            => new System.Text.Json.Nodes.JsonObject
            {
                ["judgment"] = ResponseJudge.ToStages(new Judgment { TrialId = trialId, StepNumber = 4, QuestionStepNumber = 3, QuestionId = "q-1", Scores = read ? ResponseJudge.Parse(JudgeReplyText, out _) : null })
            }.ToJsonString();

        var question = Assert.Single(RunTable.Questions(run,
        [
            RunStep("tr-v", 3, 1, EvaluationStepKind.Question, "q-1", "I can't recall that.", 2),
            RunStep("tr-v", 4, 1, EvaluationStepKind.Judge, "q-1", string.Empty, 3) with { StagesJson = Judged("tr-v", true) },
            RunStep("tr-p", 3, 1, EvaluationStepKind.Question, "q-1", "In March.", 7),
            RunStep("tr-p", 4, 1, EvaluationStepKind.Judge, "q-1", string.Empty, 8) with { Status = TrialStepStatuses.Skipped, Error = "the judge's reply held no JSON object", StagesJson = Judged("tr-p", false) }
        ]));

        Assert.Equal("Score 7.5 · accuracy 3 · depth 2 · groundedness 3 · concision 1 · LongMemEval's judge yes · strict no", question.Answers[0].Judgment);
        Assert.Equal(("accuracy", 3, true), (question.Answers[0].Criteria[0].Criterion, question.Answers[0].Criteria[0].Score, question.Answers[0].BenchmarkPassed));
        Assert.Empty(question.Answers[1].Criteria);
        Assert.Equal((ResponseJudge.Unscored, "Not judged: the judge's reply held no JSON object"), (question.Answers[1].Judgment, question.Answers[1].JudgmentDetail));

        var unjudged = Assert.Single(RunTable.Questions(run, [RunStep("tr-v", 3, 1, EvaluationStepKind.Question, "q-1", "In March.", 2)]));
        Assert.Equal((ResponseJudge.Unscored, "Not judged yet"), (unjudged.Answers[0].Judgment, unjudged.Answers[0].JudgmentDetail));
    }

    // ---- results reports ------------------------------------------------------------------------------

    // One finished run of the dog evaluation, each memory answering q-1 once and judged, Persistent with what recall packed.
    private static ReportRunSource ReportedRun(string runId, int firstMinute)
    {
        var run = RunTable.Group(
        [
            RunTrial("tr-v-" + runId, runId, MemoryParameter.None, TrialStatuses.Succeeded, firstMinute, firstMinute + 4),
            RunTrial("tr-p-" + runId, runId, MemoryParameter.Persistent, TrialStatuses.Succeeded, firstMinute + 5, firstMinute + 9)
        ], Start.AddHours(2)).Single();
        string Judged(string trialId)
            => new System.Text.Json.Nodes.JsonObject
            {
                ["judgment"] = ResponseJudge.ToStages(new Judgment { TrialId = trialId, StepNumber = 4, QuestionStepNumber = 3, QuestionId = "q-1", Scores = ResponseJudge.Parse(JudgeReplyText, out _) })
            }.ToJsonString();
        TrialStepRow[] steps =
        [
            RunStep("tr-v-" + runId, 3, 1, EvaluationStepKind.Question, "q-1", "I can't recall that.", firstMinute + 1),
            RunStep("tr-v-" + runId, 4, 1, EvaluationStepKind.Judge, "q-1", string.Empty, firstMinute + 2) with { StagesJson = Judged("tr-v-" + runId) },
            RunStep("tr-p-" + runId, 3, 1, EvaluationStepKind.Question, "q-1", "In March.", firstMinute + 6) with { PackedPrompt = "Recalled: I adopted Rex in March." },
            RunStep("tr-p-" + runId, 4, 1, EvaluationStepKind.Judge, "q-1", string.Empty, firstMinute + 7) with { StagesJson = Judged("tr-p-" + runId) }
        ];
        return new ReportRunSource(run, RunTable.Questions(run, steps),
            new Dictionary<string, (decimal Answers, decimal Judge)> { ["tr-p-" + runId] = (0.02m, 0.01m) },
            new RunRow { RunId = runId, Status = TrialStatuses.Succeeded, Note = "* **Recall**: Persistent found March." },
            steps.GroupBy(step => step.TrialId).ToDictionary(group => group.Key, group => group.ToArray()));
    }

    // A run's report holds every question once, each memory's answer with its judgment and what Eve was given, and the evaluation as it was played.
    [Fact]
    public void ARunsReportHoldsEveryAnswerWithItsJudgmentAndWhatEveWasGiven()
    {
        var report = BuildReport.ForRun(Dog(), ReportedRun("run-1", 1), "report-1", Start.AddHours(3), "Alex", "1.2026.1111.610");

        Assert.Equal((BuildReport.Form, BuildReport.FormVersion, BuildReport.RunLevel), (report.Form, report.FormVersion, report.Level));
        var question = Assert.Single(report.Questions);
        Assert.Equal(("Q001", "q-1", "In March"), (question.Label, question.QuestionId, question.ExpectedAnswer));
        Assert.Equal(new[] { "Ephemeral", "Persistent" }, question.Answers.Select(answer => answer.Memory));
        Assert.Equal((7.5, 9, true), (question.Answers[1].Score!.Value, question.Answers[1].Points!.Value, question.Answers[1].BenchmarkPassed!.Value));
        Assert.Equal("Recalled: I adopted Rex in March.", question.Answers[1].Given);
        Assert.Equal(("Groundedness", 3), (question.Answers[1].Criteria[2].Name, question.Answers[1].Criteria[2].Score));
        Assert.Equal(("run-1", 0.02m, 0.01m), (report.Runs[0].RunId, report.Runs[0].CostAnswersUsd, report.Runs[0].CostJudgeUsd));
        Assert.Equal(new[] { "Recall" }, report.Analysis.WhyThePassesDiffer.Select(line => line.Header));
        Assert.Equal(Dog().Id, report.Played?["id"]?.GetValue<string>());
    }

    // An evaluation's report takes its finished runs together, each run's passes counted apart, and leaves the answers to the runs' own reports.
    [Fact]
    public void AnEvaluationsReportTakesItsRunsTogether()
    {
        var report = BuildReport.ForEvaluation(Dog(), [ReportedRun("run-2", 30), ReportedRun("run-1", 1)], "report-2", Start.AddHours(3), "Alex", "1.2026.1111.610");

        Assert.Equal(BuildReport.EvaluationLevel, report.Level);
        Assert.Equal(new[] { "run-1", "run-2" }, report.Runs.Select(run => run.RunId));
        Assert.Empty(report.Questions);
        var persistent = report.Analysis.Memories.Single(memory => memory.Memory == "Persistent");
        Assert.Equal((2, 2, 100m), (persistent.Passes, persistent.Judged, persistent.AccuracyPercent!.Value));
    }

    // Written and read back, a report is the same report, so a stored one is as good as the one the page built.
    [Fact]
    public void AReportReadsBackAsItWasWritten()
    {
        string written = ReportJson.Write(BuildReport.ForRun(Dog(), ReportedRun("run-1", 1), "report-1", Start.AddHours(3), "Alex", "1.2026.1111.610"));

        Assert.Equal(written, ReportJson.Write(ReportJson.Read(written)));
    }

    // The Markdown is one row per question, its label, type and expected answer with each memory's score, and leaves every answer to the JSON.
    [Fact]
    public void AReportsMarkdownNamesEachQuestionAndItsExpectedAnswer()
    {
        string markdown = ReportMarkdown.Write(BuildReport.ForRun(Dog(), ReportedRun("run-1", 1), "report-1", Start.AddHours(3), "Alex", "1.2026.1111.610"));

        Assert.Contains("| Q001 | temporal-reasoning | ", markdown, StringComparison.Ordinal);
        Assert.Contains(" | In March | ", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("What eve was given:", markdown, StringComparison.Ordinal);
    }

    // A question's label is three digits, so labels sort as numbers.
    [Theory]
    [InlineData(1, "Q001")] // the first question
    [InlineData(48, "Q048")] // an A/B Test set's last
    [InlineData(500, "Q500")] // the full benchmark's last, still three digits
    public void AQuestionsLabelIsThreeDigits(int number, string label)
        => Assert.Equal(label, BuildReport.QuestionLabel(number));

    // A question's label reads as its heading in the report.
    [Theory]
    [InlineData("Q002", "Question 2")] // a label, read as its number
    [InlineData("Q500", "Question 500")] // three digits with no zero to drop
    [InlineData("Ephemeral", "Ephemeral")] // not a question's label, shown as it is
    public void AQuestionsLabelReadsAsItsHeading(string label, string heading)
        => Assert.Equal(heading, BuildReport.QuestionHeading(label));

    // A report's JSON is cut into parts no longer than PartLength, so no part meets the Event Hub's 1 MB event, and an empty one is still one part.
    [Theory]
    [InlineData(0, 1)] // empty: one empty part
    [InlineData(ReportsTable.PartLength, 1)] // exactly one part long
    [InlineData(ReportsTable.PartLength + 1, 2)] // one character over: a second part
    public void AReportIsStoredInPartsNoLongerThanTheLimit(int length, int parts)
    {
        var cut = ReportsTable.Parts(new string('x', length));

        Assert.Equal(parts, cut.Count);
        Assert.All(cut, part => Assert.True(part.Length <= ReportsTable.PartLength));
        Assert.Equal(length, cut.Sum(part => part.Length));
    }

    // A finished run is recorded once: a whole run report in this form holds it; a report with a part missing, or the evaluation's, does not.
    [Theory]
    [InlineData(BuildReport.RunLevel, "run-1", BuildReport.FormVersion, 2, true)] // the run's own report, whole
    [InlineData(BuildReport.RunLevel, "run-1", BuildReport.FormVersion, -1, false)] // a part missing
    [InlineData(BuildReport.RunLevel, "run-1", BuildReport.FormVersion - 1, 1, false)] // an earlier form
    [InlineData(BuildReport.EvaluationLevel, "", BuildReport.FormVersion, 1, false)] // the evaluation's report names no run
    public void AFinishedRunIsRecordedOnce(string level, string runId, int formVersion, int parts, bool holds)
        => Assert.Equal(holds, ReportsTable.Holds([new ReportRow("report-1", level, "tc-1", runId, formVersion, Start, "Alex", "1", parts)], "run-1"));

    // A run's duration is written as hours, minutes and seconds.
    [Theory]
    [InlineData(0, "0:00:00")] // nothing has run yet
    [InlineData(754.9, "0:12:34")] // under an hour, part seconds dropped
    [InlineData(90061, "25:01:01")] // past a day stays in hours, as Data Factory's Monitor writes it
    public void ARunsDurationIsWrittenAsHoursMinutesSeconds(double seconds, string written)
        => Assert.Equal(written, RunTable.FormatDuration(TimeSpan.FromSeconds(seconds)));

    // A run's badge reads STATE: time in one clock form.
    [Theory]
    [InlineData(42.7, "RUNNING: 0:42")] // under a minute, part seconds dropped
    [InlineData(503, "RUNNING: 8:23")] // under an hour
    [InlineData(94052, "RUNNING: 26:07:32")] // an hour or more adds hours
    [InlineData(0, "RUNNING")] // not yet started: the word alone
    public void ARunsBadgeReadsStateThenClock(double seconds, string written)
        => Assert.Equal(written, RunTable.TimedBadgeText("RUNNING", TimeSpan.FromSeconds(seconds)));

    private const string JudgeReplyText =
        "{\"verdict\": \"yes\", \"strict\": \"no\", \"accuracy\": {\"score\": 3, \"reason\": \"right\"}, \"depth\": {\"score\": 2, \"reason\": \"thin\"}, \"groundedness\": {\"score\": 3, \"reason\": \"ok\"}, \"concision\": {\"score\": 1, \"reason\": \"padded\"}}";

    // The judge's reply is read only in the shape asked for: two yes or no checks and four whole scores from 0 to 3; anything else is refused with what was wrong.
    [Theory]
    [InlineData("Here it is: " + JudgeReplyText, true, "")] // the object found inside a sentence around it
    [InlineData("no object here", false, "held no JSON object")] // a reply with no JSON at all
    [InlineData("{\"verdict\": \"maybe\"}", false, "verdict")] // a verdict that is not yes or no
    [InlineData("{\"verdict\": \"no\"}", false, "strict")] // the strict check missing
    [InlineData("{\"verdict\": \"no\", \"strict\": \"no\", \"accuracy\": {\"score\": 4}}", false, "accuracy")] // a score above the scale
    [InlineData("{\"verdict\": \"no\", \"strict\": \"no\", \"accuracy\": {\"score\": 2.5}}", false, "accuracy")] // a score that is not whole
    public void TheJudgesReplyIsReadOnlyInTheShapeAskedFor(string reply, bool read, string problemNames)
    {
        var scores = ResponseJudge.Parse(reply, out string problem);

        Assert.Equal(read, scores is not null);
        Assert.Contains(problemNames, problem, StringComparison.Ordinal);
        if (read)
            Assert.Equal(("3,2,3,1", true, (bool?)false), (string.Join(",", scores!.Scores.Select(score => score.Score)), scores.Verdict, scores.Strict));
    }

    // Each question is graded by its own benchmark's published judge where one is written here, and LongMemEval's otherwise.
    [Theory]
    [InlineData("conv-41_q026", false, "LoCoMo")] // a LoCoMo question gets Mem0's judge, the one the published bars used
    [InlineData("conv-41_q026", true, "LongMemEval")] // LoCoMo's adversarial questions, which Mem0 left out, get LongMemEval's abstention check
    [InlineData("gpt4_e414231f", false, "LongMemEval")] // a LongMemEval question gets its own
    [InlineData("beam_100k_c1_q001", false, "LongMemEval")] // a benchmark with no published judge written here yet
    public void EachQuestionGetsItsBenchmarksJudge(string questionId, bool abstention, string judge)
        => Assert.Equal(judge, ResponseJudge.BenchmarkJudge(questionId, abstention));

    // LoCoMo's check is Mem0's prompt with the question, gold answer and response put in, beside Eve's strict check.
    [Fact]
    public void ALoCoMoQuestionIsShownMem0sPrompt()
    {
        string prompt = ResponseJudge.BuildPrompt(new JudgeRequest("conv-41_q026", "multi-hop", false, "What European countries has Maria been to?", "Spain, England", "Spain."));

        Assert.Contains("(1) a question (posed by one user to another user)", prompt, StringComparison.Ordinal);
        Assert.Contains("Gold answer: Spain, England", prompt, StringComparison.Ordinal);
        Assert.Contains("Generated answer: Spain.", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("{gold_answer}", prompt, StringComparison.Ordinal);
    }

    // The judge reads the question's whole history, so a detail Eve remembers beyond the expected answer is checked against what was said;
    // the benchmark check is left as its benchmark wrote it, so the published verdict stays comparable.
    [Theory]
    [InlineData("Session Date: 2023/05/20\nUser: I went to Spain.", true)] // a history read: it is shown whole
    [InlineData("", false)] // a history that could not be read: the judge is told so
    public void TheJudgeIsShownTheHistoryBesideTheCriteria(string history, bool shown)
    {
        string prompt = ResponseJudge.BuildPrompt(new JudgeRequest("q1", "multi-session", false, "Where?", "Spain.", "Spain and London.", history));
        string check = prompt[..prompt.IndexOf("</benchmark_check>", StringComparison.Ordinal)];

        Assert.Equal(shown, prompt.Contains($"<history>\n{history}\n</history>", StringComparison.Ordinal));
        Assert.Equal(!shown, prompt.Contains("The history could not be read", StringComparison.Ordinal));
        Assert.DoesNotContain("<history>", check, StringComparison.Ordinal);
    }

    // Each session opens with its date, and each line names its speaker: LoCoMo's two people, or LongMemEval's user and assistant.
    [Theory]
    [InlineData(true, "Session Date: 2023/05/08\nJohn: Hey Maria!\nMaria: Hi John.\n\nSession Date: 2023/05/12\nJohn: Back again.\nMaria: Welcome.")] // LoCoMo, named
    [InlineData(false, "Session Date: 2023/05/08\nUser: Hey Maria!\nAssistant: Hi John.\n\nSession Date: 2023/05/12\nUser: Back again.\nAssistant: Welcome.")] // LongMemEval, unnamed
    public void TheHistoryReadsAsItWasSaid(bool named, string expected)
    {
        var at = new DateTimeOffset(2023, 5, 8, 0, 0, 0, TimeSpan.Zero);
        var exchanges = new[]
        {
            new LongMemEvalExchange(1, "s1", "k1", "2023/05/08", at, 1, "Hey Maria!", "Hi John."),
            new LongMemEvalExchange(2, "s2", "k2", "2023/05/12", at.AddDays(4), 1, "Back again.", "Welcome.")
        };

        Assert.Equal(expected, ResponseJudge.HistoryText(exchanges, named ? new SpeakerNames("John", "Maria") : null));
    }

    // The two verdicts read back from a judge step, and one written before the strict check reads as LongMemEval's with no strict verdict.
    [Theory]
    [InlineData(true, "Score 7.5 · accuracy 3 · depth 2 · groundedness 3 · concision 1 · LoCoMo's judge yes · strict no")] // judged under v1
    [InlineData(false, "Score 7.5 · accuracy 3 · depth 2 · groundedness 3 · concision 1 · LongMemEval's judge yes")] // judged before the strict check
    public void BothVerdictsReadBackFromTheJudgeStep(bool current, string summary)
    {
        var stages = ResponseJudge.ToStages(new Judgment { TrialId = "tr-1", StepNumber = 4, QuestionId = "conv-41_q026", Scores = ResponseJudge.Parse(JudgeReplyText, out _), BenchmarkJudge = ResponseJudge.LoCoMoJudge });
        if (!current)
        {
            stages.Remove("strict");
            stages.Remove("benchmarkJudge");
        }
        var row = new TrialStepRow { TrialId = "tr-1", StepNumber = 4, Kind = "judge", Status = "succeeded", RecordedAt = Start, StagesJson = new System.Text.Json.Nodes.JsonObject { ["judgment"] = stages }.ToJsonString() };

        Assert.Equal(summary, ResponseJudge.Summary(ResponseJudge.FromStages(row)!));
    }

    // The judge is shown LongMemEval's own check for the question's type, and nothing that names the trial, its memory or its model.
    [Theory]
    [InlineData("temporal-reasoning", false, "do not penalize off-by-one errors")] // the temporal check forgives a day either way
    [InlineData("knowledge-update", false, "the updated answer is the required answer")] // the update check accepts old information beside the new
    [InlineData("single-session-preference", false, "a rubric for desired personalized response")] // the preference check reads the answer as a rubric
    [InlineData("multi-session", true, "Does the model correctly identify the question as unanswerable?")] // an abstention question, whatever its type
    public void TheJudgeIsShownTheBenchmarksCheckForTheQuestionsType(string questionType, bool abstention, string expected)
    {
        string prompt = ResponseJudge.BuildPrompt(new JudgeRequest("q1", questionType, abstention, "When?", "In May.", "In May."));

        Assert.Contains(expected, prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Persistent", prompt, StringComparison.Ordinal);
    }

    // A judged trial's cost is counted apart from its answers'.
    [Fact]
    public void AJudgedTrialCountsItsJudgesCostApart()
    {
        var evaluation = Dog() with { Steps = [], Benchmark = new EvaluationBenchmark { Name = "LongMemEval", Flavor = "oracle", Revision = "r", QuestionIds = ["q1"] } };
        var trial = TrialRequests.Queued(evaluation, "tr-1", "claude-sonnet-5-5", "Alex", "b", "UTC", Start) with { Status = TrialStatuses.Succeeded };
        var question = new TrialStepRow { TrialId = "tr-1", StepNumber = 3, Kind = "question", Status = "succeeded", Prompt = "Q?", Response = "A.", ExpectedAnswer = "A", CostUsd = 0.01m, RecordedAt = Start };
        var judgment = new Judgment { TrialId = "tr-1", StepNumber = 4, QuestionStepNumber = 3, QuestionId = "q1", Scores = ResponseJudge.Parse(JudgeReplyText, out _), JudgeModel = "claude-sonnet-5-5", CostUsd = 0.0042m, JudgedAt = Start };
        var judged = new TrialStepRow
        {
            TrialId = "tr-1", StepNumber = 4, Kind = "judge", Status = "succeeded", StartedAt = Start, EndedAt = Start, RecordedAt = Start,
            StagesJson = new System.Text.Json.Nodes.JsonObject { ["judgment"] = ResponseJudge.ToStages(judgment) }.ToJsonString()
        };

        Assert.Equal("$0.0100 · judge $0.0042", TrialLines.OutcomeOf(trial, [question, judged], time => "when").TimeAndCost);
    }

    // A judgment that could not be read still writes its row, its scores null and its error kept, so a gap in Judgments is never silent.
    [Fact]
    public void AnUnreadJudgmentWritesNullScoresAndItsError()
    {
        var record = ResponseJudge.BuildRecord(new Judgment { TrialId = "tr-1", StepNumber = 4, QuestionId = "q1", Error = "the judge's reply held no JSON object", JudgedAt = Start });

        Assert.Equal(((bool?)null, (int?)null, (int?)null, (int?)null, (int?)null, (int?)null), (record.Verdict, record.Score, record.Accuracy, record.Depth, record.Groundedness, record.Concision));
        Assert.Equal(("LongMemEval", (bool?)null), (record.BenchmarkJudge, record.StrictVerdict));
        Assert.Equal("the judge's reply held no JSON object", record.Error);
        Assert.Equal("judgment", System.Text.Json.Nodes.JsonNode.Parse(SendEvent.Encode(record, SendEvent.JudgmentKind))!["RecordKind"]!.GetValue<string>());
    }
}

// The ten frozen question sets: every question in one set, each set the benchmark's mix of types with abstention its own.
public class QuestionSetTests
{
    // Shaped like LongMemEval's 500: the six types at their published counts, 30 of them abstention questions spread across five types.
    private static IReadOnlyList<LongMemEvalQuestionKey> Benchmark()
    {
        var counts = new (string Type, int Questions, int Abstentions)[]
        {
            ("single-session-user", 70, 6), ("single-session-assistant", 56, 0), ("single-session-preference", 30, 0),
            ("multi-session", 133, 12), ("temporal-reasoning", 133, 6), ("knowledge-update", 78, 6)
        };
        return counts.SelectMany(type => Enumerable.Range(0, type.Questions).Select(index =>
            new LongMemEvalQuestionKey($"{type.Type}-{index:000}{(index < type.Abstentions ? "_abs" : string.Empty)}", type.Type, index < type.Abstentions))).ToArray();
    }

    // Every set the same size, and the remainder of each type in no set: 6+5+3+12+12+7+3 = 48 dealt to each, 20 of 500 left over.
    [Fact]
    public void EverySetHoldsTheSameNumberOfQuestionsAndTheRemainderIsLeftOut()
    {
        var assigned = LongMemEvalQuestionSets.Assign(Benchmark());

        Assert.Equal(480, assigned.Count);
        Assert.All(Enumerable.Range(1, LongMemEvalQuestionSets.Count), set => Assert.Equal(48, LongMemEvalQuestionSets.IdsOf(set, assigned).Count));
    }

    // Parallel forms: every set holds exactly the same count of every stratum, the floor of its tenth.
    [Fact]
    public void EverySetHoldsTheSameCountOfEachType()
    {
        foreach (var row in LongMemEvalQuestionSets.Breakdown(Benchmark()))
        {
            Assert.All(row.PerSet, count => Assert.Equal(row.Benchmark / LongMemEvalQuestionSets.Count, count));
            Assert.Equal(row.Benchmark % LongMemEvalQuestionSets.Count, row.LeftOut);
        }
    }

    // Abstention is its own stratum, so every set gets its three rather than a random few.
    [Fact]
    public void AbstentionIsDealtAsItsOwnStratum()
    {
        var abstention = LongMemEvalQuestionSets.Breakdown(Benchmark()).Single(row => row.Stratum == LongMemEvalPublication.AbstentionFilter);

        Assert.Equal(30, abstention.Benchmark);
        Assert.All(abstention.PerSet, count => Assert.Equal(3, count));
    }

    // Frozen: the same question lands in the same set whatever order the rows are read in.
    [Fact]
    public void TheSetsDoNotDependOnTheOrderTheQuestionsAreRead()
        => Assert.Equal(LongMemEvalQuestionSets.Assign(Benchmark()), LongMemEvalQuestionSets.Assign(Benchmark().Reverse().ToArray()));

    // A later version deals a different split, so v1's sets never move under the evaluations drawn from them, and it is as balanced.
    [Fact]
    public void ALaterVersionDealsADifferentEquallyBalancedSplit()
    {
        var first = LongMemEvalQuestionSets.Assign(Benchmark());
        var second = LongMemEvalQuestionSets.Assign(Benchmark(), "v2");

        Assert.NotEqual(first.OrderBy(entry => entry.Key).Select(entry => entry.Value), second.OrderBy(entry => entry.Key).Select(entry => entry.Value));
        Assert.All(Enumerable.Range(1, LongMemEvalQuestionSets.Count), set => Assert.Equal(48, LongMemEvalQuestionSets.IdsOf(set, second).Count));
    }

    // A regenerate saves the version after the highest, and the list reads newest first with v1, the rule, always in it.
    [Theory]
    [InlineData(new string[0], "v2", "v1")] // nothing saved yet: only v1
    [InlineData(new[] { "v2", "v3" }, "v4", "v3,v2,v1")] // saved in order
    [InlineData(new[] { "v3", "", "x", "v2" }, "v4", "v3,v2,v1")] // a blank or a stray name is not a version
    public void ANewVersionFollowsTheHighestAndTheListIsNewestFirst(string[] saved, string next, string listed)
    {
        Assert.Equal(next, LongMemEvalQuestionSets.NextVersion(LongMemEvalQuestionSets.Ordered(saved)));
        Assert.Equal(listed, string.Join(",", LongMemEvalQuestionSets.Ordered(saved)));
    }

    // The versions are read fuzzily, so before the first New version makes the table the page still reads v1 rather than failing.
    [Fact]
    public void TheVersionsReadAnswersV1EvenBeforeTheTableExists()
        => Assert.Equal("union isfuzzy=true QuestionSetVersions, (print Version = \"v1\") | distinct Version", QuestionSetVersionTable.Query);

    // Each question set's line says its size and its count of each type, so sets can be seen to be alike.
    [Fact]
    public void EachSetsLineSaysItsSizeAndItsCountPerStratum()
        => Assert.Equal(
            "Set 1 · 48 questions · single-session-user 6 · single-session-assistant 5 · single-session-preference 3 · multi-session 12 · temporal-reasoning 12 · knowledge-update 7 · abstention 3",
            LongMemEvalQuestionSets.SetLine(1, LongMemEvalQuestionSets.Breakdown(Benchmark())));

    // The breakdown gives each type's share, its count per set and what is left over, so no question is lost without notice.
    [Fact]
    public void TheBreakdownSaysEachStratumsShareItsCountPerSetAndWhatIsLeftOver()
    {
        var update = LongMemEvalQuestionSets.Breakdown(Benchmark()).Single(row => row.Stratum == "knowledge-update");

        Assert.Equal("knowledge-update · 72 · 14.4% of the benchmark · per set 7 7 7 7 7 7 7 7 7 7 · 2 left over", LongMemEvalQuestionSets.BreakdownLine(update));
    }

    // The total line says how many sets of what size and how many questions are left over.
    [Fact]
    public void TheTotalLineSaysTheSetSizeAndWhatIsLeftOver()
        => Assert.Equal(
            "Question sets v1: 10 sets of 48, the same count of every type in each; 20 of the 500 questions are left over",
            LongMemEvalQuestionSets.TotalLine(LongMemEvalQuestionSets.Breakdown(Benchmark())));

    // A criterion's 0 to 3 is shown on the score's ten, so the score is the plain average of its criteria.
    [Theory]
    [InlineData(0, "0.0")] // the bottom
    [InlineData(2, "6.7")] // between whole numbers
    [InlineData(3, "10.0")] // the top
    public void EachCriterionIsShownOutOfTen(int score, string expected)
        => Assert.Equal(expected, ResponseJudge.CriterionText(score));

    // A page and a report name each criterion by its shown term; anything else is shown as the rubric names it.
    [Theory]
    [InlineData("accuracy", "As Expected")] // the answer matches the expected one
    [InlineData("depth", "Depth")] // it carries all the answer needs
    [InlineData("groundedness", "Groundedness")] // nothing unsupported about the user
    [InlineData("concision", "Concision")] // nothing extra
    [InlineData("tone", "tone")] // a criterion added later, shown as the rubric names it
    public void EachCriterionIsNamedByTheRubricsTerm(string criterion, string expected)
        => Assert.Equal(expected, ResponseJudge.ShownName(criterion));

    // The judge's 12 points shown on a 0 to 10 scale, one decimal.
    [Theory]
    [InlineData(12, "10.0/10")] // the top
    [InlineData(9, "7.5/10")] // a score that falls between whole numbers
    [InlineData(0, "0.0/10")] // the bottom
    public void TheScoreIsShownOutOfTen(int composite, string expected)
        => Assert.Equal(expected, ResponseJudge.OutOfTenText(composite));
    // ---- token reduction: a better response for fewer tokens, the score read first ---------------------------

    // A succeeded run's heading carries its best memory's Benchmark Score and Partial Credit, its rubric score and its place.
    [Theory]
    [InlineData(1, "Persistent · Benchmark Score: 100% · Partial Credit: 50% · Rubric Score: 4.2/10 · 1st of 3")] // one question against studies of 1,540, said by the chart's groups and not a tag
    [InlineData(1540, "Persistent · Benchmark Score: 100% · Partial Credit: 50% · Rubric Score: 4.2/10 · 1st of 3")] // as many questions as the studies asked
    public void ASucceededRunsHeadingSaysHowItScoredAndWhereItRanks(int questions, string expected)
    {
        var answer = new RunAnswer("t-1", "Persistent", "Succeeded", "Spain.", null, null, string.Empty)
        {
            BenchmarkPassed = true,
            StrictPassed = false,
            Partial = new PartialCredit(0.5m, ["England"], []),
            BenchmarkJudge = ResponseJudge.LoCoMoJudge,
            Composite = 5
        };
        RankedResult[] ranked =
        [
            new("Persistent", "Claude Sonnet 5.5", 56, "locomo", questions, 100m, true),
            new("Full context · Chhikara et al.", "GPT-4o-mini", null, "locomo", 1540, 72.9m, false),
            new("Mem0 · Chhikara et al.", "GPT-4o-mini", null, "locomo", 1540, 66.9m, false)
        ];

        Assert.Equal(expected, RunReview.Headline("Persistent", [answer], ranked));
    }

    // The chart's two groups: Eve's Benchmark Score and Partial Credit under Question-Specific first, then the studies' totals under Comparable Scores.
    [Fact]
    public void TheChartGroupsTheStudiesTotalsApartFromEvesQuestions()
    {
        RankedResult[] ranked =
        [
            new("Full context · Chhikara et al.", "GPT-4o-mini", null, "locomo", 1540, 72.9m, false),
            new("Persistent", "Claude Sonnet 5.5", 56, "locomo", 2, 50m, true)
        ];

        var groups = AccuracyRanking.Grouped(ranked, ["Persistent"], [("Persistent", new PassAccuracy(75m, 2, 1))]);

        Assert.Equal("Question-Specific: Persistent · Benchmark Score 50, Persistent · Partial Credit 75|Comparable Scores: Full context · Chhikara et al. 72.9",
            string.Join("|", groups.Select(group => $"{group.Name}: " + string.Join(", ", group.Rows.Select(row => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{row.Name} {row.Accuracy:0.#}"))))));
    }

    // A word recall found is highlighted wherever it stands as a whole word, any case, so the turn shows why it was packed.
    [Theory]
    [InlineData("My Ferrari model, the ferrari", "ferrari", "3,7|22,7", "a name twice, either case")]
    [InlineData("models are not a model", "model", "17,5", "whole words only, not inside another")]
    [InlineData("nothing here", "", "", "nothing found, nothing marked")]
    public void AFoundWordIsMarkedWhereItStands(string text, string found, string expected, string equivalenceClass)
        => Assert.True(expected == string.Join("|", RunReview.FoundWords(text, found.Length > 0 ? [found] : []).Select(range => $"{range.Start},{range.Length}")), equivalenceClass);

    // A summary is kept as the model wrote it, and a reply that found no fact is no summary, so its lane stays empty.
    [Theory]
    [InlineData("  Alex's dog is Biscuit.  ", "Alex's dog is Biscuit.", "a fact, trimmed")]
    [InlineData("NONE", "", "no fact found")]
    [InlineData("none.", "", "no fact found, in another case and with a period")]
    public void ASummaryKeepsItsFactsAndNothingElse(string reply, string kept, string equivalenceClass)
        => Assert.True(kept == TurnSummary.Clean(reply), equivalenceClass);

    // Each Author TranscriptEntities keeps is named on screen as its lane, the Prompt asking and the Response answering.
    [Theory]
    [InlineData("User", "Prompt", "the asker's words")]
    [InlineData("EveSummary", "Response Summary", "the answer's summary")]
    [InlineData("Graph", "", "not a lane")]
    public void AnAuthorIsNamedAsItsLane(string author, string lane, string equivalenceClass)
        => Assert.True(lane == TranscriptLanes.Of(author), equivalenceClass);

    // Nothing picked highlights every found word; a pick narrows it to the picked.
    [Theory]
    [InlineData("", "model|cars", "nothing picked, every found word")]
    [InlineData("model", "model", "one picked, that one alone")]
    public void PickedWordsNarrowTheHighlight(string picked, string expected, string equivalenceClass)
        => Assert.True(expected == string.Join("|", RunReview.MarkedWords(["model", "cars"], picked.Length > 0 ? [picked] : [])), equivalenceClass);

    // A pill's hover says each piece of its sum in a few words, where the word was met included, and what it adds to the turn's score.
    [Fact]
    public void AMatchReadsAsPromptAndTranscript()
    {
        var term = new TermScore("model", 1, "Noun>Noun") { Share = 100, Weight = 0.01, Matched = "model" };
        Assert.Contains("what it met in Prompt Summary", PackRanking.PillExplanation(term with { Lane = TranscriptLanes.PromptSummary }), StringComparison.Ordinal);
        Assert.Equal("0.0100", PackRanking.Weighted(term));
        Assert.Equal("'model': the word in the prompt\n→ 'model': what it met in Transcript\n1.000: how close their meanings are, 1 being the same\n"
            + "× 0.0100: its weight, 1 over the 100% of turns it is found in\n= 0.0100: what it adds to the score", PackRanking.PillExplanation(term));
    }

    // A memory not yet judged, as while a run plays, stands as two ghost rows rather than being left out.
    [Fact]
    public void AMemoryNotYetJudgedStandsAsGhostRows()
    {
        RankedResult[] ranked = [new("Mem0 · Chhikara et al.", "GPT-4o-mini", null, "locomo", 1540, 66.9m, false)];

        var eve = AccuracyRanking.Grouped(ranked, ["Persistent"], []).Single(group => group.Name == AccuracyRanking.QuestionSpecific);

        Assert.Equal(new[] { ("Persistent · Benchmark Score", true), ("Persistent · Partial Credit", true) }, eve.Rows.Select(row => (row.Name, row.IsGhost)));
    }

    // Partial Credit over passes: each pass's mean credit, then the mean of the passes; an answer judged before it was asked is left out.
    [Theory]
    [InlineData("0.5", "50")] // Spain of England and Spain, one pass
    [InlineData("0.5;1", "75")] // two passes, 50% and 100%
    [InlineData("0.5,1;none", "75")] // one pass of two answers; the other pass judged before Partial Credit
    public void PartialCreditIsTheMeanOfEachPassesMeanCredit(string passes, string percent)
    {
        var read = passes.Split(';').Select(pass => pass.Split(',').Select(credit => new RunAnswer("t-1", "Persistent", "Succeeded", "Spain.", null, null, string.Empty)
        {
            Partial = credit == "none" ? null : new PartialCredit(decimal.Parse(credit, System.Globalization.CultureInfo.InvariantCulture), [], [])
        }).ToArray()).ToArray();

        Assert.Equal(percent, BenchmarkAccuracy.PartialOverPasses(read).Percent!.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
    }

    // One line says what the partial credit was and what was wrong with the answer.
    [Theory]
    [InlineData("0.5", "England", "", "Partial Credit: 50% · Missed: England")] // Spain named, England left out
    [InlineData("0.5", "England", "France", "Partial Credit: 50% · Missed: England · Wrong: France")] // and a country she never visited
    [InlineData("1", "", "", "Partial Credit: 100%")] // every part given
    public void PartialCreditSaysWhatWasMissedAndWhatWasWrong(string credit, string missed, string wrong, string line)
    {
        static string[] Items(string list) => list.Length == 0 ? [] : list.Split(',');
        Assert.Equal(line, new PartialCredit(decimal.Parse(credit, System.Globalization.CultureInfo.InvariantCulture), Items(missed), Items(wrong)).Line);
    }

    // The judge's partial credit is read from its reply and kept through the step it is stored in; a reply without one, or with a credit out of range, has none.
    [Theory]
    [InlineData("{\"credit\": 0.5, \"missed\": [\"England\"], \"wrong\": []}", "Partial Credit: 50% · Missed: England")] // as the judge is asked to write it
    [InlineData("{\"credit\": 1.5, \"missed\": [], \"wrong\": []}", "")] // a credit past 1 is not one
    [InlineData("null", "")] // a reply from before Partial Credit was asked
    public void PartialCreditIsReadFromTheJudgesReplyAndKept(string partial, string line)
    {
        var read = PartialCredit.From(System.Text.Json.Nodes.JsonNode.Parse(partial));
        Assert.Equal(line, read?.Line ?? string.Empty);
        Assert.Equal(line, PartialCredit.From(read?.ToJson())?.Line ?? string.Empty);
    }

    // The run's cost chart: Eve's packed tokens against full context's over the questions with a history, each priced at the input rate.
    [Theory]
    [InlineData("3.00", "Vendor Threaded 1500 $0.0045|eve 150 $0.0005")] // priced at $3 a million input tokens
    [InlineData("", "Vendor Threaded 1500 unpriced|eve 150 unpriced")] // no rate, so tokens alone
    public void ARunsCostChartSetsEveAgainstFullContext(string rate, string expected)
    {
        decimal? perMillion = rate.Length > 0 ? decimal.Parse(rate, System.Globalization.CultureInfo.InvariantCulture) : null;

        var bars = TokenReduction.RunCostBars([(true, 50, 1000), (false, 100, 500), (null, 10, 0)], perMillion);

        Assert.Equal(expected, string.Join("|", bars.Select(bar => $"{bar.Label} {bar.Tokens} {(bar.Dollars is decimal dollars ? "$" + dollars.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) : "unpriced")}")));
    }

    // The chart's hover says the reduction over every compared question, and a run with no history to compare with has no chart at all.
    [Fact]
    public void ARunSaysItsTokenReductionOnTheChart()
    {
        Assert.Equal("Token reduction 90%: 150 tokens packed against 1,500 in the vendor thread", TokenReduction.ReductionLine([(true, 50, 1000), (false, 100, 500), (null, 10, 0)]));
        Assert.Empty(TokenReduction.RunCostBars([(true, 50, 0)], 3m));
        Assert.Equal("312 of 9,840 tokens packed, 3% of full context", TokenReduction.QuestionLine(312, 9840));
        Assert.Equal("312 of 9,840 tokens packed, 3% of the vendor thread", TokenReduction.QuestionLine(312, 9840, "the vendor thread"));
    }

    // Under Eve's bar its tokens say what share of the vendor thread's they are; under the vendor thread's, the tokens alone.
    [Fact]
    public void EvesBarSaysItsShareOfTheVendorThread()
        => Assert.Equal(["1,500 tokens", "150 tokens (10.0%)"], TokenReduction.RunCostBars([(true, 50, 1000), (false, 100, 500)], null).Select(bar => bar.TokensText));

    // The packed prompt and the history are counted by one rule, whitespace words times 1.33, so the two are alike.
    [Fact]
    public void BothSidesAreEstimatedByTheSameRule()
    {
        Assert.Equal(5, TokenReduction.Words("What European countries has Maria"));
        Assert.Equal(6, TokenReduction.Estimate("What European countries has Maria"));
        Assert.Contains("| where Who in (\"tr-1-q1\")", TokenReduction.HistoryQuery(["tr-1-q1"], ["turn-9"]), StringComparison.Ordinal);
        Assert.Contains("| where TranscriptId !in (\"turn-9\")", TokenReduction.HistoryQuery(["tr-1-q1"], ["turn-9"]), StringComparison.Ordinal);
    }
}


