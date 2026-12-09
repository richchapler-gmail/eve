# eve-interface

`eve-interface` is the WinUI 3 desktop app for Eve, on.NET 8. It is where a person talks to Eve, where every stage of a turn is visible, and where every Azure resource Eve runs on is deployed and checked. The memory work happens in the functions in `evefunctionapp` (`eve-functions`) and in Azure Data Explorer; the desktop calls them as the person signed in.

## The side bar

The groups are mostly verbs and their pages nouns. One group is expanded at a time.
- **System**: one yellow bar under the header for what is left, UPDATES AVAILABLE (a newer push, looked for on opening and every ten minutes, installed after three minutes unless Update Later is pressed), TEST PENDING or DEPLOY PENDING, whose one press does it and everything after it: Update Now pulls the newest push of what Follow names, Latest or Main, builds it and installs it, reading the branch again before it installs, and the build opened again tests and deploys what changed, each opening Log on its own lines; Deploy (every Azure resource as one row, deployed and confirmed from here); Configure, one page with Models, Channels, Transcripts (the similarity threshold and the assistant's weight as percents, the most transcripts packed and the turns before each) and Instructions (the instructions in force, added, edited and deleted) as tabs across its top; Log, what every group did, a pressed line shown whole in the pane below it, with Copy, Copy Errors, Cancel for the tests and Follow for Update on its bar; and Cost, what the vendors billed
- **Data**: Metadata (Sources, the word lists and place lists fnParse reads, each imported here; Words, every word they hold with its parts; Locations; Exclusions, words never made nodes), Transcript (recorded turns, newest first and one to a page, each with its summaries, its chunks and two time charts, Real time and Async), Graph (the Ant Trails nodes and edges, in 3D), Chunks (every chunk by its tier, Bronze and Silver, with who it reads, its kind, how many it folds and its turns, a Tier filter and Fold chunks, which starts a run of the hourly fold pipeline), Cache (what EntityVectors holds, the newest 50 and a check_cache Test box), Benchmarks (each published benchmark as a card that downloads and loads it), Questions (every loaded question, with its contest), Question Sets (fixed sets dealt from them) and Governance (Purge's Content, one shared-purge function per ticked kind, with Users beneath it, each choice narrowing the other; Backfill beside it sends the chosen people's turns back through embed_turn to be summarized under the current rules)
- **Evaluate**: the evaluation chosen in the selector at the page's upper right, with `<New evaluation>` as its first choice; History (its runs), Run (a run's trials, passes and answers), Conversation (a question's whole thread with each turn's recall score) and the evaluation editor

The code behind the System and Data pages is named for them: `Deploy/`, `Test/`, `Import/` (the Metadata pages' imports) and `Purge/`, each its own namespace under `maas`.

## A turn

Both channels run the same stages; the desktop runs them in `MainWindow.Turn.cs`, and `run_turn` in the function app runs the same order for tests.

1. **Receive**: The turn gets its identity and its channel
2. **Analyze**: Declared findings about the prompt, read from Azure Data Explorer; since 1.2026.1203.1914 none of them is packed
3. **Enrich**: The Enrich function embeds the prompt with `embed_text` for its own turn, keeps the prompt's nouns with `parse_nouns`, beside the places it names with `parse_locations`, embeds each with `embed_text`, has `query_transcript` score past turns against each noun, and ranks them with RankTurns by Word Sum. It excludes the current turn, keeps turns above the similarity threshold up to the packed-turn cap, and packs each with the exchange just before it in its conversation, found by `PreviousTurnId` (the pair before, outside the cap). Where a benchmark names its two speakers, as LoCoMo does, the pack says their names in place of "you said" and "Eve said". No model is called
4. **Submit**: fnGenerate sends the person's words and the packed prompt to the answering model, Anthropic's API, with the key read from Key Vault. The answer streams into the bubble as it is written
5. **Deliver**: The whole answer is drawn once. After delivery send_event puts the turn on the Event Hub, as Claude's turns are; embed_turn, in the function app on its own consumer group, embeds it with embed_text and sends it on to `Transcripts`; Data Explorer finds its nouns and places as it lands, and embed_entity_vectors then gives each new one its vector. A turn Submit did not answer is not recorded
6. **Remember, out of band**: Update policies in Azure Data Explorer run `fnParseRows` on each new `Transcripts` row and append noun and verb occurrences to `Nodes` and `Edges`; `NodeFirstAndLastSeen` materializes noun entities

Prepare runs once at the start of a conversation: it starts a stopped Data Explorer cluster, reads the model key and warms the function app, as the function app's identity.

### What reaches the model

Every Submit is one message: the packed prompt, with nothing carried over from earlier turns. The Messages API keeps no state. `ConversationThread` holds the session's turns only for the Transcripts, Words and Tokens counts under the prompt box. Recall is the only way an earlier turn reaches the model, and it searches every recorded turn except the one being answered, so a turn too recent to have reached `Transcripts` is not found.
- **Conversation id**: Groups a conversation's exchanges in `Transcripts`, and is what Prepare runs for. New Conversation mints a new one; it does not change what recall can see
- **Session id**: Fixed for the app run, and groups log records only

## The Cost page

The top is a dashboard of what the vendors billed and nothing else: Anthropic's cost report and Azure Cost Management, as the daily costs pipeline captured them, each with the last day it has reported, the month-to-date and projected table, the month's daily bars and the month by who was paid. Below it is one table, by vendor, then part (an Anthropic model or an Azure resource), then UTC day, then the day's items (Eve's calls for that model, or Azure's meters); a click opens a row. There is no declared budget anywhere: see `eve-documentation/DECISIONS.md#decision-the-cost-dashboard-shows-only-what-the-vendors-report`.

Each call is also priced from its tokens against the `Rates` table, which is what the table's call items show.

## One standard for claims

A claim is exactly as strong as the evidence behind it, and says what that evidence covers. It has four faces:

- **Overclaiming**: A failed, refused or unparseable read stays distinguishable from a successful read of nothing. A `bool` from IO, `?? []` on an error path and a `catch` returning a default each turn a fault into an answer
- **Underclaiming**: A probe that asked for one named thing and got a real answer has confirmed it, and says so
- **Unevidenced claiming**: A declared setting that no code reads reports a comparison that never happened
- **Unscoped claiming**: A summary that counts a subset names the subset

See `eve-documentation/DECISIONS.md#decision-a-probe-reports-what-it-saw-and-never-guesses` and `#decision-a-failed-read-is-not-an-empty-result`.

## How to run the app

Prerequisites: Windows with Visual Studio 2026 or a compatible WinUI workload, the.NET 8 SDK, and an Azure subscription and tenant you can sign in to. Nothing else has to exist first: the app deploys its own Entra application registration and everything downstream from Deploy.

From Visual Studio: open `eve.slnx`, set `eve-interface` as the startup project, choose `x64` and start. If the tenant and subscription are missing, enter them on Deploy.

From a terminal:

```powershell
dotnet build.\eve.slnx -p:Platform=x64
```

Pass the platform: `eve.slnx` lists `ARM64` first, so a bare build leaves the `x64` output the packaged app runs untouched.

### Installed, without Visual Studio

Run `tools\publish-package.ps1` from the clone once, in PowerShell. It makes and trusts the signing certificate, builds a signed `maas.msix` into `maas-packages` beside the clone (`C:\Users\you\source\repos\maas-packages`), writes `maas.appinstaller` next to it, and installs eve, which then opens from Start.
- **After that, it keeps itself current**: Each time eve opens, and when System, Update is pressed, it runs the script with `-Pull`, which fast-forwards the clone's checked-out branch and builds a new `maas.msix` if the push changed the build number in `Package.appxmanifest`, then installs it and opens again; Deploy All's Desktop Package row builds the same package when it is out of date. A clean clone moves on its own to the newest open branch when its own branch has merged or been carried forward onto that one, and to main when none is open
- **The certificate**: Self-signed, named for the manifest's publisher, `CN=adoe`, and trusted once with one permission prompt. Deploy All never makes or trusts one, because it runs inside the packaged app, where either would land in the app's private copy of the store; with none it says to run the script by hand
- **Beside the clone, not in AppData**: A packaged app's writes to AppData land in its own private copy, which App Installer never reads, so the package lives where both can see it
- **It still needs the clone**: `appsettings.json`, the deploy record, Deploy All's publishing of eve-functions and System's Test all come from the clone the package was built from, whose path the build stamps in; moving or deleting the clone breaks them. A package built on one machine finds no clone on another
- **One copy at a time**: Visual Studio's Run registers the same app unsigned and replaces the installed one; double-click `maas.appinstaller` to put the installed one back. Either swap clears eve's local settings, such as the window's size and place
- **The Windows App Runtime**: eve depends on Windows App SDK 1.8, which Visual Studio has already installed on a development machine; a machine without it needs the runtime first

### Two stale-artifact traps

- **Compiled XAML lives in `resources.pri`, not in the DLL**: Sideloading by copying `eve-interface.dll` alone runs new code against old markup and fails at startup with a `XamlParseException` that names nothing. Copy `resources.pri` with it, or redeploy the package
- **`dotnet test` can run a stale test assembly**: Build the test project first and run with `--no-build`, or use `test.ps1`

## Configuration

Declared values, never a secret, come from environment variables first, then the tracked `appsettings.json` at the repository root, then values typed on Deploy. Discovered values come from the last deploy result; a typed override wins until the next deployment replaces the value it overrides.

Environment variables:

- `AZURE_TENANT_ID`
- `MAAS_FUNCTION_APP_CLIENT_ID`, the application registration's client id, which names the API your token is asked for
- `MAAS_FOUNDRY_TENANT_ID`, `MAAS_FOUNDRY_HOST`, `MAAS_FOUNDRY_PROJECT`, `MAAS_FOUNDRY_ACCOUNT_NAME`
- `MAAS_FUNCTION_ENRICH_URI`, `MAAS_FUNCTION_PROCESS_URI`, `MAAS_FUNCTION_TRANSCRIBE_URI`, each overriding one function's route
- `MAAS_DATA_EXPLORER_TRANSCRIPTS_TABLE`, `MAAS_DATA_EXPLORER_APP_LOGS_TABLE`, `MAAS_DATA_EXPLORER_COSTS_TABLE`, `MAAS_DATA_EXPLORER_RATES_TABLE`

The Data Explorer query URI and database come from the deploy result's `dataExplorerQueryUri` and `dataExplorerDatabase`; the function routes from `callHandlerHost`, or `https://evefunctionapp.azurewebsites.net` when none is recorded.

## Authentication

Every call is made as you, through one interactive Entra sign-in cached on disk; nothing signs in as the application registration, which holds no secret. See `eve-documentation/DECISIONS.md#decision-callers-sign-in-as-themselves`.
- **Client**: The Azure CLI public client `04b07795-8ddb-461a-bbee-02f9e1bf7b46`, which the application registration pre-authorizes for `user_impersonation`
- **Token cache**: The `eve-foundry` cache, with one authentication record per tenant as `eve\azure-auth-record-{tenant}.json` under the package's `LocalCache\Local`; delete it to force a fresh sign-in
- **Functions in `evefunctionapp`**: `api://{clientId}/user_impersonation`; App Service authentication validates the token and the function admits it only if you hold the `Functions.Invoke` app role
- **Azure Data Explorer**: `https://api.kusto.windows.net/.default`
- **Event Hub**: `https://eventhubs.azure.net/.default`, never a key
- **Sign-in**: `https://ai.azure.com/.default`

## Azure resources Eve deploys

Every resource is created or reconciled by a step in `Deploy/`, one row on Deploy, and lives in the resource group `eve` in West US 3. Names are permanent, composed from `permanentPrefix`; a deploy reuses what it finds and reconciles its declared settings, and never recreates a resource. The rows, their order, parents and declared settings are in `Deploy/deploy-manifest.json`.

| Resource | Step |
| --- | --- |
| Entra application registration `eveappregistration` and its service principal, exposing the API's scope and app role; no secret | `DeployAzureApplicationRegistration` |
| Every grant, one **Role Assignment {who} {what}** row per grantee and resource | `DeployRoleAssignment` |
| Resource group `eve` | `DeployPermanentResourceGroup` |
| Key Vault `evevault`, with `eve-anthropic-key` and `eve-anthropic-admin-key` | `DeployKeyVault`, `DeployAnthropicKey`, `DeployAnthropicAdminKey` |
| Foundry account `evefoundry`, project `proj-default` and model deployments (embeddings) | `DeployMicrosoftFoundry`, `DeployMicrosoftFoundryProject`, `DeployMicrosoftFoundryModel` |
| Azure Data Explorer `evedataexplorer`, database `evedatabase`, one row per table and per function | `DeployAzureDataExplorer`, `DeployDataExplorerTable`, `DeployDataExplorerFunction` |
| Model prices appended to `Rates` | `DeployModelRates` |
| Event Hubs namespace `eveeventhub` and hub `records`, and the connection Data Explorer ingests it through | `DeployAzureEventHub`, `DeployDataExplorerEventHubConnection` |
| API Management `eveapimanagement`, Developer tier, with the system-assigned identity it calls the function app as | `DeployAzureApiManagement` |
| The gateway's Functions.Invoke on the function app | `DeployRoleAssignment` (Role Assignment API Management Call Handler) |
| Eve Functions, the function app's routes called as the gateway, and Eve MCP at `/eve-mcp/mcp` with the enrich_prompt and send_event tools | `DeployApiManagementMcpServer` |
| Data Factory `evedatafactory`, its linked service and dataset | `DeployAzureDataFactory` |
| `{prefix}pipeline_costs` with `evetrigger_costs`, the daily capture of Azure's and Anthropic's costs | `DeployDataFactoryCostsPipeline` |
| `{prefix}pipeline_fold` with `{prefix}trigger_fold`, the hourly fold of Bronze chunks into Silver, at most 3 new a run | `DeployDataFactoryFoldPipeline` |
| `{prefix}pipeline_trial`, which plays a trial one step per call to the function app, pausing where a step waits | `DeployDataFactoryTrialPipeline` |
| Function app `evefunctionapp`, its plan, settings, App Service authentication, network and private endpoint | `DeployAzureCallHandler`, `DeployCallHandlerNetwork` |
| Storage account named by `storageAccountName`, created by the step when missing and adopted when present, because its name is unique across Azure and cannot be composed; it holds the function app's package | `DeployAzureCallHandlerStorage` |
| The `eve-functions` package published into the function app | `DeployAzureCallHandlerCode` |

### Deploy

A depth-first walk of the tree is what Deploy All runs, and Deploy on a row runs that row and everything beneath it. Dependencies that cross branches are stated on the row rather than drawn by nesting. A step never announces its own verdict: it hands off to a probe that asks Azure, and the badge reports what Azure said.

| Badge | Means |
| --- | --- |
| `UNCONFIRMED` | Nothing established yet |
| `CONFIRMING` | Asking Azure now |
| `RUNNING` | Deploying now |
| `PENDING` | Waiting for its turn in this deploy |
| `CONFIGURATION PENDING` | Waiting on a value set on Configure; the row's comment names it |
| `CONFIRMED` | Read live and found, and every declared setting matched |
| `NOT PROVEN` | What can be read matches, and something still has to happen before it can be confirmed |
| `DIVERGENT` | Found, and different from what the repository declares; Deploy on the row publishes the difference |
| `FAILED TO CONFIRM` | Azure was asked and could not answer |
| `ERROR` | Azure answered and the answer is bad: absent, or built by a step that failed |

`MANUAL` rides beside a row's state when a person does that step's work.

A collapsed row speaks for the rows it hides, so it reads, for example, `RUNNING · 2 below` while work beneath it runs. Expand opens every row, with a choice to show repeated rows; Collapse closes them.

## Data Explorer tables

`Transcripts` (one `Exchange` row per turn, `Feedback` rows apart), `Logs` (one table typed by a `Type` value), `Nodes`, `Edges` and `NodeFirstAndLastSeen` (Ant Trails), `TranscriptEntities` and `EntityVectors` (each turn's nouns and places, and each distinct text's vector once), `Costs`, `Rates`, `AzureCosts`, `AnthropicCosts`, `Heuristics`, `HeuristicEntries`, `HeuristicScores`, `Learnings` and `LearnState` (Learn's, unread while it is buried), `Instructions`, `TurnConfigurations`, `Evaluations`, `Runs`, `Reports`, `Trials`, `TrialSteps`, `Judgments`, `Questions` and `Conversations` (every benchmark's), `QuestionSetVersions`, `ContestedQuestions`, `Words_Treebank`, `Words_WordNet`, `Words_Wiktionary` and `Words_Brown` (read together through the `Words` function), `Locations_GeoNames` (read through the `Locations` function), `ExcludedWords` (the stop list) and `EventHubRecords` (where every record lands before update policies route it by `RecordKind`). The schema script is `Deploy/eve-graph-schema.kql`, and each table's declared columns are in `Deploy/deploy-manifest.json`. `Payload` property names are PascalCase and case-sensitive.

## Key files

- **Clients of the function app**: `Providers/GenerateClient.cs`, `Providers/EnrichClient.cs`, `Providers/TranscribeClient.cs`, `Providers/TurnRunner.cs` (one Submit, streamed or whole, shared with `run_turn`) and `Providers/FunctionAppRoutes.cs`
- **Data Explorer**: `Data/KustoStore.cs` (query and command transport), `Data/KustoTable.cs` (the one reader of query responses), `Data/TranscriptStore.cs`, `Data/DataExplorerLogStore.cs` with `Data/LogQuery.cs`, `Data/GraphNodesReader.cs`, `Data/GraphTrailsReader.cs`, `Data/KustoRowRenderer.cs`, `Data/SendEvent.cs` (send_event, the one sender to the records hub, with `Data/EventRecords.cs`)
- **Cache**: `MainWindow.Cache.cs` (the Cache page) and `Data/TextCache.cs` (`ReadVectors`, the one reader of EntityVectors every caller shares, and how a vector is shown)
- **Costs**: `MainWindow.Cost.cs`, `Data/CostLedger.cs`, `Data/CostAnalysis.cs`, `Data/CostTree.cs`, `Data/CostShares.cs`, `Data/CostStore.cs`
- **Enrich**: `MainWindow.Lexicons.cs` (Lexicons, Words, and `ParseSentenceAsync`), `MainWindow.Exclusions.cs`, `Data/LexiconTagging.cs`, `Data/ExcludedWordsTable.cs`, `Deploy/eve-graph-schema.kql` (fnParse, every part a word has), `Data/RecallQueries.cs` (the reads fnEnrich runs), `Data/RankTurns.cs` (the ranking), `Data/PackFunction.cs` (the recall settings' lets), `Data/TranscriptQueryFunction.cs` (query_transcript, which fnEnrich calls), `MainWindow.RecallSimilarity.cs` (Enrich, Settings), `MainWindow.Instructions.cs` (the Instructions page), `MainWindow.EnrichFlow.cs`, `Providers/EnrichTest.cs` and `Data/PackOutcome.cs` (Enrich's rows in Chat's prompt bubble)
- **Footer**: `MainWindow.Footer.cs` and `Data/FooterStatus.cs`, the one bar and line every page's progress, result and failure is said on, coloured by its state
- **Page bar**: `Controls/PageBar.cs` with `Data/PageBarLayout.cs`, the one bar over a page, buttons at the left and filters at the right, and `Controls/FilterField.cs`, the filter with its funnel
- **Graph**: `MainWindow.Graph.cs`, `Data/GraphSnapshot.cs` and `Assets/Graph`, a vendored 3D force graph served to WebView2 from a virtual host; a snapshot is Ready, Empty, NotConfigured or Failed, and anything but Ready is drawn natively
- **Deploy**: `Deploy/IDeployStep.cs`, `Deploy/DeployProbe.cs`, `Deploy/DeployStepRow.cs`, `Deploy/DeployTreeEntry.cs`, `Deploy/DeployTreeCollapse.cs`, `Deploy/DeployColumnLayout.cs`, `Deploy/DeployState.cs`, `Deploy/DeployResultFile.cs`, `Azure/ConfigurationInspector.cs` (which source a value came from)
- **Evaluation**: `MainWindow.EvaluationAuthor.cs` (the Evaluate pages), `MainWindow.Testing.cs` (the evaluation editor), `MainWindow.Trials.cs` (queuing a run), `Data/PlayedSteps.cs` (a benchmark question's steps), `Data/TrialLines.cs`, `Data/TrialMemory.cs`, `Data/BenchmarkAccuracy.cs`, `Data/ResponseJudge.cs`, `Data/ResultsReport.cs` and `Data/ReportsTable.cs` with `MainWindow.Reports.cs` (a run's and an evaluation's results report), `Data/ChallengeAssessment.cs` and `Data/EvidenceChain.cs` (a finished run's challenge and each answer's chain of evidence)
- **Logging**: `Diagnostics/AppLog.cs`, whose lines reach the `Logs` table through the Event Hub

## Troubleshooting

- **Data Explorer reads fail with.**: The cluster is stopped. Prepare starts it and the desktop shows "Preparing resources" until it runs; if the start fails, start it in the Azure portal
- **Queries return 403**: The identity making them lacks its database roles. For the desktop, re-run Role Assignment You Data Explorer; for the function app or Data Factory, its own Role Assignment row. Reading needs `viewers` and writing `ingestors`, and neither includes the other
- **Data Explorer is not configured**: The deploy result has no `dataExplorerQueryUri`; run the Azure Data Explorer row
- **Nobody is signed in**: Run any Deploy row to sign in
