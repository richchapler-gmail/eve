# eve-tests

`eve-tests` is the .NET 8 xUnit project for Eve. It calls production code with no network: the desktop's and the function app's dependency-free files are linked into the test assembly as `Compile` items, because a project reference would pull in WinUI or a different target framework, and external services are replaced by scripted transports and fake credentials.

## Running the tests

GitHub runs the suite on every push and, on main, writes its verdict, each failure and the governance audits to Logs as Type test. On a computer:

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

- **AnalyzeLiveTests.cs**: The Analyze function against the live database, category `analyze`
- **AnalyzeQueryTests.cs**: The Analyze queries the desktop builds and the rows it reads
- **AnsweringModelTests.cs**: The model seats, families and remembered model ids
- **AnthropicKeyTests.cs**: The Anthropic key: declared once, supplied by a person, read from Key Vault
- **ConfigureTabTests.cs**: Configure's groups and settings; the Instructions page's table
- **ConnectionAndProbeGuardTests.cs**: Probe retries, the wait for a new site's host name, deploy startup decisions and how a probe's result is reported
- **CostLedgerTests.cs**: Pricing calls from tokens, the vendor cost reads, the Costs dashboard figures and its expandable table
- **DataFactoryPipelineTests.cs**: The costs and trial pipeline definitions the deploy publishes
- **DeployEngineTests.cs**: The deploy state file, the deploy result contract and how a deploy round runs; resource names Azure accepts, which steps a change reaches, and what opening a tab does first
- **DeployTreeEdgeTests.cs**: Dependencies between the Deploy page's rows
- **DeployWireHarness.cs**: Shared test plumbing: a scripted HTTP handler and a recording handler for deploy requests
- **DocumentationLayoutTests.cs**: The layout of eve-documentation
- **EnrichClientTests.cs**: The desktop's Enrich client against a scripted endpoint
- **EnrichFunctionTests.cs**: The Enrich function: recall by noun and by meaning, packing, the embedding and its logs
- **EvaluationTests.cs**: Evaluations and what the Evaluate pages draw from them: the saved shape, the rules that stop a save, a benchmark question's steps, runs and passes, the judge's scores, the Analysis's arithmetic, a trial's memory and steps, and the results report and its parts in Reports
- **EventHubIdentityTests.cs**: The records Event Hub reached by identity only
- **GenerateClientTests.cs**: fnGenerate's client: typed refusals, no retries, the caller it records
- **GenerateFunctionTests.cs**: fnGenerate, run_turn and the hosting pieces every function shares; the trial pieces read_benchmark_question, check_recorded and judge_response on their own
- **GraphSchemaTests.cs**: The Data Explorer schema script, the Transcripts columns and the vector encoding
- **GraphViewTests.cs**: The Graph view's readers, wire format and page
- **KustoDatabasePrincipalsTests.cs**: Reading database principals back for a role probe
- **KustoTests.cs**: Which Kusto responses are retried, row lifetime and Kusto text escaping
- **LoadHistoryTests.cs**: Load history on its own: a slice of a question's sessions into Transcripts per call, and nothing for Ephemeral
- **LogsTabTests.cs**: Logs' queries, the get_logs and read_logs tools, and failure reporting
- **OneLogTests.cs**: The one Logs table: every component's Type, and every line in a turn carrying its id and channel
- **ManagerJobTests.cs**: The managers' jobs on the factory's clock: how one is asked, what a tick does with it, and what it may never do
- **PermanentResourceTests.cs**: Permanent resources reported, never replaced
- **PhotosTests.cs**: Photos: the words written inside a picture, the pieces it is sent in, and the row it is found by
- **PurgeMemoryTests.cs**: The purge pieces: each shared-purge function's own kind
- **RawBaselineTests.cs**: The Raw baseline: the bare prompt, one stateless call, nothing fed back
- **SignedInUserAccessTests.cs**: Your access to the Foundry account, asserted on the requests sent
- **StartupAuthenticationPolicyTests.cs**: How the desktop signs in at startup
- **DeployManifestTests.cs**: The permanent-resource manifest and its settings
- **DeploySurfaceTests.cs**: The Deploy page's rows and badges
- **DeployTreeFilterTests.cs**: A check box's glyph, a bar box's state and how a source's step is said
- **TokenAccountingTests.cs**: Charging each model call to its own ledger
- **TokenCachingTests.cs**: When the token cache asks its credential again
- **TranscribeFunctionTests.cs**: The Transcribe function: the row, the prompt and response embeddings, an MCP turn of prompt and response alone under its channel, and the send; the response embedding the desktop reads back
- **GatherChangeTests.cs**: What Hearth picks from a change for its reader, and how she reads it from her clone
- **ServiceTests.cs**: eve-service's pass over its jobs, its install, its self-update and reading main
- **TranscriptTabTests.cs**: The transcript reads the web's pages draw from, and the search on Raw
- **TurnRecordTests.cs**: One turn record, sent after delivery
