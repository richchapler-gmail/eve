# eve-interface

`eve-interface` is the WinUI 3 desktop app for eve, on .NET 8, and since 1.2026.1215 it is one window with no pages. It keeps itself up to date on this computer, shows What's New, and installs eve-service, which runs the deploy rows that need the owner. Every page, Memory, Queue, Evaluate and Manage, is on the web interface, reached through eve's MCP tools; deploying is GitHub's and eve-service's: `eve-documentation/DECISIONS.md#decision-github-and-eve-service-deploy-and-the-desktop-does-not`.

## The window

- **Header**: eve at the left; at the right the signed-in name, with Sign Out, and under it the build and Check for Updates
- **The bar under the header**: a newer push counting down to install, with Update Later, Update Now and close, or the update running
- **What's New**: the releases this build carries, five to a page, each copied whole when pressed, drawn as the web's are
- **The status bar**: what is running now

The window opens once: opening eve again, from Start or the tray's Open Desktop App and Check for Updates, brings it forward and checks for updates there. It installs eve-service once per build (`Service/EveServiceInstall.cs`). It no longer tests or deploys: GitHub does both on every merge.

## The code here

Most of this project is not the window. Its folders are the source the function app, eve-deploy, eve-service and eve-tests link as `Compile` items through `eve-linked-source.props`: `Data/` (Data Explorer, recall, packing, costs, evaluations), `Deploy/` (every deploy step, the manifest and the Bicep files), `Providers/` (the clients of the function app), `Purge/`, `Azure/` (sign-in), `Diagnostics/` and `Import/`. The window's own code is `MainWindow.*`, `App.xaml.cs`, `Styles.xaml` and `Themes/`.

## One standard for claims

A claim is exactly as strong as the evidence behind it, and says what that evidence covers. It has four faces:

- **Overclaiming**: A failed, refused or unparseable read stays distinguishable from a successful read of nothing. A `bool` from IO, `?? []` on an error path and a `catch` returning a default each turn a fault into an answer
- **Underclaiming**: A probe that asked for one named thing and got a real answer has confirmed it, and says so
- **Unevidenced claiming**: A declared setting that no code reads reports a comparison that never happened
- **Unscoped claiming**: A summary that counts a subset names the subset

See `eve-documentation/DECISIONS.md#decision-a-probe-reports-what-it-saw-and-never-guesses` and `#decision-a-failed-read-is-not-an-empty-result`.

## How to run the app

Prerequisites: Windows with Visual Studio 2026 or a compatible WinUI workload and the .NET 8 SDK. Azure is deployed by GitHub, not by the app.

From Visual Studio: open `eve.slnx`, set `eve-interface` as the startup project, choose `x64` and start.

From a terminal:

```powershell
dotnet build .\eve.slnx -p:Platform=x64
```

Pass the platform: `eve.slnx` lists `ARM64` first, so a bare build leaves the `x64` output the packaged app runs untouched.

### Installed, without Visual Studio

Run `tools\publish-package.ps1` from the clone once, in PowerShell. It makes and trusts the signing certificate, builds a signed `maas.msix` into `maas-packages` beside the clone (`C:\Users\you\source\repos\maas-packages`), writes `maas.appinstaller` next to it, and installs eve, which then opens from Start.
- **After that, it keeps itself current**: Each time eve opens, and every ten minutes, it runs the script with `-Pull`, which fast-forwards the clone's checked-out branch and builds a new `maas.msix` if the push changed the build number in `Package.appxmanifest`, then installs it and opens again. A clean clone moves on its own to the newest open branch when its own branch has merged or been carried forward onto that one, and to main when none is open
- **The certificate**: Self-signed, named for the manifest's publisher, `CN=adoe`, and trusted once with one permission prompt. The packaged app never makes or trusts one, since either would land in its private copy of the store; with none it says to run the script by hand
- **Beside the clone, not in AppData**: A packaged app's writes to AppData land in its own private copy, which App Installer never reads, so the package lives where both can see it
- **It still needs the clone**: `appsettings.json`, the deploy record and eve-service's install all come from the clone the package was built from, whose path the build stamps in; moving or deleting the clone breaks them. A package built on one machine finds no clone on another
- **One copy at a time**: Visual Studio's Run registers the same app unsigned and replaces the installed one; double-click `maas.appinstaller` to put the installed one back. Either swap clears eve's local settings, such as the window's size and place
- **The Windows App Runtime**: eve depends on Windows App SDK 1.8, which Visual Studio has already installed on a development machine; a machine without it needs the runtime first

### Two stale-artifact traps

- **Compiled XAML lives in `resources.pri`, not in the DLL**: Sideloading by copying `eve-interface.dll` alone runs new code against old markup and fails at startup with a `XamlParseException` that names nothing. Copy `resources.pri` with it, or redeploy the package
- **`dotnet test` can run a stale test assembly**: Build the test project first and run with `--no-build`, or use `test.ps1`

## Configuration

Declared values, never a secret, come from environment variables first, then the tracked `appsettings.json` at the repository root, then the untracked `appsettings.local.json`. Discovered values come from the last deploy result.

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

Every resource is created or reconciled by a step in `Deploy/`, run by `eve-deploy` in GitHub or, for the rows only a person can run, by eve-service on the owner's device, and lives in the resource group `everg` in West US 3. Names are permanent, composed from `permanentPrefix`; a deploy reuses what it finds and reconciles its declared settings, and never recreates a resource. The rows, their order, parents and declared settings are in `Deploy/deploy-manifest.json`.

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
| `{prefix}pipeline_costs`, the nightly capture of Azure's and Anthropic's costs, run by `{prefix}pipeline_nightly` | `DeployDataFactoryCostsPipeline` |
| `{prefix}pipeline_nightly` with `{prefix}trigger_nightly`, the one nightly schedule: the costs and the redo side by side, then Validate eve | `DeployDataFactoryNightlyPipeline` |
| `{prefix}pipeline_fold` with `{prefix}trigger_fold`, the hourly fold of Bronze chunks into Silver, at most 3 new a run | `DeployDataFactoryFoldPipeline` |
| `{prefix}pipeline_trial`, which plays a trial one step per call to the function app, pausing where a step waits | `DeployDataFactoryTrialPipeline` |
| Function app `evefunctionapp`, its plan, settings, App Service authentication, network and private endpoint | `DeployAzureCallHandler`, `DeployCallHandlerNetwork` |
| Storage account named by `storageAccountName`, created by the step when missing and adopted when present, because its name is unique across Azure and cannot be composed; it holds the function app's package | `DeployAzureCallHandlerStorage` |
| The `eve-functions` package published into the function app | `DeployAzureCallHandlerCode` |

### Deploy

A depth-first walk of the manifest's tree is what `eve-deploy` runs. Dependencies that cross branches are stated on the row rather than drawn by nesting. A step never announces its own verdict: it hands off to a probe that asks Azure, and Logs records what Azure said. The web interface's Manage, Deploy shows the newest GitHub and person runs and each step's latest outcome, failures first.

## Data Explorer tables

`Transcripts` (one `Exchange` row per turn, `Feedback` rows apart), `Logs` (one table typed by a `Type` value), `Nodes`, `Edges` and `NodeFirstAndLastSeen` (Ant Trails), `TranscriptEntities` and `EntityVectors` (each turn's nouns and places, and each distinct text's vector once), `Costs`, `Rates`, `AzureCosts`, `AnthropicCosts`, `Heuristics`, `HeuristicEntries`, `HeuristicScores`, `Learnings` and `LearnState` (Learn's, unread while it is buried), `Instructions`, `TurnConfigurations`, `Evaluations`, `Runs`, `Reports`, `Trials`, `TrialSteps`, `Judgments`, `Questions` and `Conversations` (every benchmark's), `QuestionSetVersions`, `ContestedQuestions`, `Words_Treebank`, `Words_WordNet`, `Words_Wiktionary` and `Words_Brown` (read together through the `Words` function), `Locations_GeoNames` (read through the `Locations` function), `ExcludedWords` (the stop list) and `EventHubRecords` (where every record lands before update policies route it by `RecordKind`). The schema script is `Deploy/eve-graph-schema.kql`, and each table's declared columns are in `Deploy/deploy-manifest.json`. `Payload` property names are PascalCase and case-sensitive.

## Key files

- **Clients of the function app**: `Providers/GenerateClient.cs`, `Providers/EnrichClient.cs`, `Providers/TranscribeClient.cs`, `Providers/TurnRunner.cs` and `Providers/FunctionAppRoutes.cs`
- **Data Explorer**: `Data/KustoStore.cs` (query and command transport), `Data/KustoTable.cs` (the one reader of query responses), `Data/SendEvent.cs` (send_event, the one sender to the records hub, with `Data/EventRecords.cs`)
- **Recall and packing**: `Data/RecallQueries.cs`, `Data/RankTurns.cs`, `Data/PackFunction.cs`, `Data/TranscriptQueryFunction.cs` and `Deploy/eve-graph-schema.kql`
- **Costs**: `Data/CostLedger.cs`, `Data/CostAnalysis.cs`, `Data/CostTree.cs`, `Data/CostAnswer.cs`, `Data/CostStore.cs`
- **Deploy**: `Deploy/IDeployStep.cs`, `Deploy/DeployProbe.cs`, `Deploy/DeployStepCatalog.cs`, `Deploy/DeployScheduler.cs` and `Deploy/DeployState.cs`, run by `eve-deploy`; `Deploy/WebInterface.cs`, the web interface's one page
- **The window**: `MainWindow.Update.cs` (looking for and installing a newer build), `MainWindow.WhatsNew.cs`, `MainWindow.Footer.cs` with `Data/FooterStatus.cs`, and `Service/EveServiceInstall.cs`
- **Logging**: `Diagnostics/AppLog.cs`, whose lines reach the `Logs` table through the Event Hub

## Troubleshooting

- **Data Explorer reads fail**: The cluster is stopped; if it does not start on the next call, start it in the Azure portal
- **Queries return 403**: The identity making them lacks its database roles. For a person, the Role Assignment You Data Explorer row; for the function app or Data Factory, its own Role Assignment row. Reading needs `viewers` and writing `ingestors`, and neither includes the other
- **Data Explorer is not configured**: The deploy result has no `dataExplorerQueryUri`; run the Azure Data Explorer row
