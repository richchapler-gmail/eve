# eve-tests

`eve-tests` is the.NET 8 xUnit project for Eve. It calls production code with no network: the desktop's and the function app's dependency-free files are linked into the test assembly as `Compile` items, because a project reference would pull in WinUI or a different target framework, and external services are replaced by scripted transports and fake credentials.

## Running the tests

In the app, Prepare then Test: Run builds eve-functions and eve-tests and runs the suite, lists every case with what its comment says it proves, and a new build runs it on its own at start. From a terminal, for a day the app does not build:

```powershell
.\test.ps1
```

`test.ps1` builds eve-interface and eve-functions each on its own, then eve-tests, then runs the C# suite. A failed build stops it. The category `analyze` (the live Analyze function) is left out unless a `--filter` is passed.

## Rules

- **No source-text assertions**: A test calls the code and checks what it returns; it never reads a `.cs`, `.py`, `.json`, `.xaml`, `.kql` or `.ps1` file for a string
- **One file per area**: A new case goes in the file that already covers the behaviour, not a new file per issue or round
- **Named theory rows**: Every `InlineData` or member-data row names the equivalence class it covers; generated or random inputs are not tests
- **Absence guards expire**: A check that something is gone is deleted the round after the removal ships

## Files

- **AiRouteTests.cs**: The deployed answering route and its model rows
- **AnalyzeLiveTests.cs**: The Analyze function against the live database, category `analyze`
- **AnalyzeQueryTests.cs**: The Analyze queries the desktop builds and the rows it reads
- **AnsweringModelTests.cs**: The model seats, families and remembered model ids
- **AnthropicKeyTests.cs**: The Anthropic key: declared once, supplied by a person, read from Key Vault
- **CancellationLifetimeTests.cs**: Cancelling a superseded run without disposing what is still in use
- **CheckRecordedTests.cs**: Wait until recorded's check: the turn it is asked about, and the last trial turn when it can read one
- **ConfigureTabTests.cs**: Configure's groups and settings
- **ConnectionAndProbeGuardTests.cs**: Probe retries, the wait for a new site's host name, deploy startup decisions and how a probe's result is reported
- **CostLedgerTests.cs**: Pricing calls from tokens, the vendor cost reads, the Costs dashboard figures and its expandable table
- **DataFactoryPipelineTests.cs**: The costs and trial pipeline definitions the deploy publishes
- **DelivererTests.cs**: Deliver on the desktop, including the streamed answer drawn as it is written
- **DeployEngineTests.cs**: The deploy state file, the deploy result contract and how a deploy round runs
- **DeployNamingAndCascadeTests.cs**: Resource names Azure accepts, and which steps a change reaches
- **DeployTreeEdgeTests.cs**: Dependencies between the Deploy page's rows
- **DeployWireHarness.cs**: Shared test plumbing: a scripted HTTP handler and a recording handler for deploy requests
- **DocumentationLayoutTests.cs**: The layout of eve-documentation
- **EnrichClientTests.cs**: The desktop's Enrich client against a scripted endpoint
- **EnrichFunctionTests.cs**: The Enrich function: recall by noun and by meaning, packing, the embedding and its logs
- **EvaluationTests.cs**: Evaluations and what the Evaluate pages draw from them: the saved shape, the rules that stop a save, a benchmark question's steps, runs and passes, the judge's scores, the Analysis's arithmetic, a trial's memory and steps, and the results report and its parts in Reports
- **EventHubIdentityTests.cs**: The records Event Hub reached by identity only
- **GenerateClientTests.cs**: fnGenerate's client: typed refusals, no retries, the caller it records
- **GenerateFunctionTests.cs**: fnGenerate, run_turn and the hosting pieces every function shares
- **GraphSchemaTests.cs**: The Data Explorer schema script, the Transcripts columns and the vector encoding
- **GraphViewTests.cs**: The Graph view's readers, wire format and page
- **InstructionsTabTests.cs**: The Instructions table: naming a new instruction and reading what is in force
- **JudgeResponseTests.cs**: The judge on its own: one call through fnGenerate with its own instruction, and its reply read into scores
- **KustoDatabasePrincipalsTests.cs**: Reading database principals back for a role probe
- **KustoTests.cs**: Which Kusto responses are retried, row lifetime and Kusto text escaping
- **LoadHistoryTests.cs**: Load history on its own: a slice of a question's sessions into Transcripts per call, and nothing for Ephemeral
- **LogsTabTests.cs**: The Logs tab's queries, paging and failure reporting
- **OneLogTests.cs**: The one Logs table: every component's Type, and every line in a turn carrying its id and channel
- **PermanentResourceTests.cs**: Permanent resources reported, never replaced
- **PromptKeyTests.cs**: What Enter does in the prompt box
- **PurgeMemoryTests.cs**: The purge pieces: a trial's purge step and each shared-purge function's own kind
- **RawBaselineTests.cs**: The Raw baseline: the bare prompt, one stateless call, nothing fed back
- **ReadBenchmarkQuestionTests.cs**: Reading a benchmark question, or a reason that says what to do about it
- **SignedInUserAccessTests.cs**: Your access to the Foundry account, asserted on the requests sent
- **StageResultTests.cs**: Each stage row's result line, including Deliver's record half
- **StartupAuthenticationPolicyTests.cs**: How the desktop signs in at startup
- **DeployManifestTests.cs**: The permanent-resource manifest and its settings
- **DeploySurfaceTests.cs**: The Deploy page's rows and badges
- **DeployToolbarTests.cs**: What opening a tab does on the UI thread
- **DeployTreeFilterTests.cs**: The Deploy page's filter box and content-sized columns
- **TokenAccountingTests.cs**: Charging each model call to its own ledger
- **TokenCachingTests.cs**: When the token cache asks its credential again
- **TranscribeFunctionTests.cs**: The Transcribe function: the row, the prompt and response embeddings, an MCP turn of prompt and response alone under its channel, and the send
- **TranscriptTabTests.cs**: The Transcript tab's paging and display
- **TurnRecordTests.cs**: One turn record, sent after delivery
