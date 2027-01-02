# eve

`eve` is a .NET 8 solution for an AI memory reached through MCP, and its persistent memory architecture experiments.

The repository is intentionally flat: five projects, all starting with `eve-`, at the repository root. Inside `eve-interface`, `Deploy/` holds every deploy step eve-deploy runs, `Import/` the imports, and `Purge/` what a purge empties.

## What this is, in one paragraph

Eve is a memory that any chat reaches through her MCP tools, with a web interface as her administrative and analysis console. Most assistants forget everything between sessions, or paper over it by stuffing prior transcripts into the prompt. Eve instead breaks a turn into named stages — Prepare, Receive, Analyze, Enrich, Submit and Deliver, with Transcribe recording the turn after it — so each one can be built and judged on its own. GitHub deploys her Azure resources on every merge; tenant-wide prerequisites and adopted resources are documented separately.

## Architecture diagrams

The current architecture and deployment paths are drawn in `eve-documentation/eveDiagram.drawio`. It includes the Ant Trails update policies, the trial pipeline in Azure Data Factory, and the shared Azure resources. Open it at [app.diagrams.net](https://app.diagrams.net) or with the draw.io extension in VS Code. On the web interface each of its pages opens from the i hanging off the corner of what it explains, and so do the rules of each tier of memory. A dashed box is not built yet, or is built and does not run by itself; its words say which. The first page, memory rule set, is the design memory is being built toward, and its dashed boxes are Tin Node, Bronze Node, the Bronze Edge that Bronze Node's prompt makes and Silver Edge and Gold Edge, which are built and switched off, and Node Attributes, which is not built. As of January 2, 2027:

- **Built and running**: User Prompt with its spelling correction, Parse Words, drawn on Prompt-Response in the box Nodes, Bronze Chunk, Bronze Node, Silver Chunk, Silver Node and Response. Both Silvers are made of each thing said as soon as its Bronze is kept, while Silver Follows Bronze is on under Settings, Packing.
- **Running through nodes**: Match Nodes is one query, and Pull Associated, Match Chunks and Pack Prompt are the next, given the matched nodes by name. While Recall Through Nodes is on under Settings, Packing, as it has been since December 30, 2026, it matches the nodes, reads only the turns they lead to, scores what stands on them and packs the best five for each part that pass the page's two tests. Prompt-Response draws an answer in five boxes, User Prompt, Nodes, Chunks, Pack and Response: Nodes is Parse Words and Match Nodes, Chunks is Pull Associated and Scoring, and Pack is Merge and Pack Prompt, and the i of each says how long its two took. With it off, every chunk is scored by its cosine similarity with each part of the prompt and by nothing else. try_recall shows the two side by side
- **Running on a schedule**: Gold Chunk and Gold Node, while Gold On A Schedule and Gold Nodes On A Schedule are on under Settings, Packing, as they have been since December 31, 2026. The five-minute clock looks back from each new Silver memory at similar Silver and Gold of the same speaker not compared before, by six prompts, keep facts, drop trivia, name topic, marry duplicates, improve language and check sources; a fact with nothing to join is Gold alone, since Gold goes by quality and meaning and not by how often a thing was said. It puts each new Silver node in the Gold node of its thing, by two, join names and improve names. make_gold_chunks and make_gold_nodes do the same for a few named by hand, kept only when asked. What kept Gold before, by an older prompt, is paused
- **Not built**: Node Attributes, Gold Edge's pass over all of Gold at night, and Check Edges, the second prompt drawn in Bronze Edge

## Project layout

- `eve-interface/` - the WinUI desktop app, which updates itself and installs eve-service, and the shared source every other project links: Data Explorer, recall, costs, evaluations and every Azure deploy step
- `eve-service/` - eve's service on the owner's device: the tray icon, the deploy rows only a person can run, and keeping itself current from main
- `eve-functions/` - the function app `evefunc`: Prepare, enrich_prompt, fnGenerate, Transcribe, the turn, a trial's start and steps, and the shared purges, the stages every caller shares. The phone it once answered was removed on 2026-10-30; the private archive repository's `PHONE-2026-10.md` says how to bring it back
- `eve-tests/` - xUnit tests for memory behavior and for architectural invariants that would otherwise break silently
- `eve-deploy/` - Deploy All: `eve-deploy all` runs the manifest's rows against the instance GitHub deploys, eve, `eve-deploy person` the rows only a person can run, and `eve-deploy names` checks its global names first. Its README holds the one-time setup
- `eve-linked-source.props` - the eve-interface and eve-functions files that build without Windows, linked by eve-tests and eve-deploy alike
- `eve-documentation/` - the changelog, backlog, report card and diagram; about building Eve, never read at runtime
- `tools/` - a developer's `start-change.sh` and `finish-change.sh`, the checks and the line, and hand-run helpers: `tools/kusto/query.ps1` for ad hoc KQL, `tools/hearth` to make Hearth from an empty box
- `test.ps1` - builds every project and runs the C# suite; GitHub runs it on every push
- `appsettings.json` - Shared non-secret deployment defaults: region, resource name prefixes, and the model deployments to create
- `eve.slnx` - Visual Studio solution file that references the root-level projects

`eve-interface` is the only project that runs locally as an application. `eve-functions` is hosted, and is built and published into Azure by a deploy step rather than run from the machine.

Values that identify a person or their Azure live in `appsettings.local.json` beside `appsettings.json`, which git ignores; copy `appsettings.local.example.json` to start one, or type the tenant and subscription on Deploy, which writes them there. It holds:

- `tenantId`, `subscriptionId`, `foundryTenantId` - the Azure tenant and subscription Eve deploys into
- `administrators` - the sign-in names that see every page of the app; with none listed, whoever signs in on the clone does
- `eveUsers` - the people who may use Eve MCP, each `{"email": …, "displayName": …, "create": true}`, `create` making the account in the tenant when Entra does not hold it
- `apiManagementPublisherName`, `apiManagementPublisherEmail` - the owner API Management requires; the person deploying when not set
- `trustedDeviceCertificate` - Hearth's public certificate as one line of base64, the only key its door on the gateway trusts; none set, the key last named is kept, and before any is named Hearth is let in nowhere (`eve-service/README.md`, MakeDeviceKey, says how to read it)
- `backupCertificate` - the public half of the owner's backup key as base64, written by `tools/hearth/make-backup-key.ps1`, which the home backup is locked to
 No secret is held in any file: people call as themselves, Eve's services as their managed identities, and the two Anthropic keys and the GitHub token live only in Key Vault.

## Memory architecture orientation

Eve is being built around staged persistent memory rather than direct transcript stuffing. A turn runs the stages the prompt diagram draws:

1. **Receive** takes the prompt in on its channel and gives the turn its identity
2. **Analyze** derives the turn's declared findings before recall; since 1.2026.1203.1914 none of them is packed
3. **Enrich** embeds the prompt and finds its nouns and places, matches them to the nodes made before, scores the memories those nodes stand on, Gold, Silver and Bronze, by how close each is in meaning to what was said and by nothing else, and packs the instructions in force with the best few. A chunk is one statement cut from a side of a turn, as said (Bronze), a whole memory of one matter (Silver) or what is so of one side of one thing, from one turn or many (Gold); no whole transcript is searched or packed. No language model is called
4. **Submit** sends the person's words and packed prompt to the answering model through fnGenerate
5. **Deliver** returns the response in the person's channel and logs whether it arrived in full or was interrupted, and where; after delivery it records the completed interaction in `Transcripts`: every channel through send_event, and run_turn and a trial's history load through the same code in process: embed_text embeds the prompt and the response before the send, Data Explorer then finds the turn's nouns and places, and embed_entity_vectors gives each new one its vector

Outside the turn, update policies in Azure Data Explorer run on each Exchange transcript as it lands: `fnParseRows` tags its words and the policies append noun and verb occurrences to `Nodes` and `Edges`; `NodeFirstAndLastSeen` materializes noun entities.

Recall is what Enrich does. It searches the chunks of every recorded turn except the one being answered; Enrich is never sent a conversation id, so a turn from the conversation being held now is recallable once it is recorded and cut into chunks. The app session id is separate and groups log records for the app run.

The current graph is Ant Trails: update policies in Azure Data Explorer produce noun and verb occurrences in `Nodes` and `Edges` from each new transcript, and `NodeFirstAndLastSeen` materializes noun entities. `BronzeNodes` and `BronzeEdges` stand beside them for what the Bronze Node prompt names and joins, and `NodeTypes` holds the types it may give. While that prompt is in use under Prompts, embed_turn asks it about what was said, beside Real-Time Chunk, and writes both tables; it is off. While Bronze Nodes From The Prompt is on under Settings, Packing, as it has been since January 2, 2027, Silver, recall and the graph read them for every side of a turn the prompt has read, and `Nodes` and `Edges` for the rest, by one rule, `BronzeRows`. `SilverEdges` holds the joins somebody really said, each once between two Silver nodes, and each turned down with why, made by judge edges and group edges right after the turn's Silver nodes while Judge Edges is in use; it is off too. `GoldEdges` holds what is said between two Gold nodes once, by one plain name, with every Silver edge that says it, and each that a later one ended, made by join edges and name relations on the five-minute clock while Join Edges is in use, and off as well. The graph draws Gold in place of Silver in place of Bronze, and recall reads no edge. Governing what memory holds — accepted facts, preferences, corrections, and provenance — remains future work.

What was said climbs three tiers, one road for memories and for nodes, drawn as the Medallion lane on the diagram's prompted page. The transcript itself is never changed: Conversations, Raw finds any of them by words in any order, words in quotation marks or a day, in what was said, answered or pasted and in the memories made from it (get_transcripts).

- **Bronze** is fast and may be wrong: embed_turn cuts a turn into single statements, reading the one turn before it only to tell what words like "that" or "yes" point to (Bronze Padding, under Settings, Packing), waiting up to 45 seconds for that turn to land and never taking an older one in its place, and an update policy picks its nouns and places with no model. While Prompt Kept At Once is on, under the same Settings, what is said is kept this way as it is said, and its answer joins it under the same turn; one that is never answered stays Bronze. Nothing is taken away
- **Silver takes out errors**, right after, by follow_bronze. A memory that is not so is refused. A word that was no thing where it was said makes no node, is neither drawn on the graph nor matched by recall for that turn, and why is kept in `NodeVerdicts`. What it turns down, Bronze stops remembering: see Quality Cop below; the forms of one word are put together. It looks up nothing older, so a thing said twice may stand twice
- **Gold joins duplicates**: every name for one thing in one node, and a pair it is unsure of is left apart and written down in `PromptSteps` for a person; and the facts of one subject and topic in one memory. Each runs on the clock while its switch is on, Gold On A Schedule and Gold Nodes On A Schedule, both on since December 31, 2026; a Gold from before then was made by an older prompt that is paused

Each Silver and Gold keeps the ids of everything beneath it, which get_node_lineage reads back for a node. What each of Silver's prompts did on the way, a word or a memory at a time, is kept in `PromptSteps` in the same send, with when that prompt was asked and how long it took to answer, and get_transcript_turn gives it with the turn.

## Quality Cop

Silver controls Bronze's quality. Bronze is fast and may be wrong, so what Silver turns down, for memories and for nodes alike, Bronze stops remembering too, or a joke or a wrong line would come back by the side door. It is drawn beside Silver's rules, from the i on Silver Chunk and on Silver Node.

- **What counts**: a line named behind a memory that a prompt dropped, whatever the reason, a joke, momentary, worth nothing, a guess or a missing key fact; a line behind one still refused when the last prompt is done; and a word that was no thing where it was said
- **What doesn't**: a line a kept memory also stands on; one left out because another memory tells of it; one no prompt named; one refused and then written again right; and every line of a message whose Silver failed or was never made
- **What happens**: a line turned down is neither recalled nor behind a node on the graph, and a word goes from the graph once every line that says it in that message is turned down. A word that was no thing is neither drawn nor matched, in that one message and never everywhere
- **When**: a word leaves at once. A line leaves while Leave Out What Silver Dropped or Leave Out What Silver Refused is on, each a switch of its own under Settings, Packing
- **Nothing is deleted**: the transcript keeps the line, `SilverQuarantine` keeps why it was turned down and `NodeVerdicts` why a word was, and Chunk Creation and Node Creation draw each struck through with its reason
- **How one comes back**: the newest reading counts, so when its message is read again and it passes, it is remembered again; a line cut again in other words is read afresh

## Where things actually stand

| Stage | State | Detail |
| --- | --- | --- |
| Record | Working | Every turn lands in Azure Data Explorer `Transcripts` through the Event Hub |
| Enrich | Working | Packs the instructions in force and the recalled chunks, the same for the desktop and for Claude through enrich_prompt; no turn is ever packed |
| Recall | Working, early | Chunks, never whole transcripts, are found through the nodes the prompt's words match and scored by meaning alone; the best few for each part of the prompt are packed, above a similarity bar. Both are set on the web. The current turn is excluded, and a turn too recent to have been recorded is not found |
| Evaluate | Missing | A model reading the recalled turns against the prompt and writing instructions for the answer returns as its own step; see `Prompt v2 · Evaluate after recall` in `eve-documentation/BACKLOG.md` |
| Use | Partial | Enriched memories reach the final prompt, but nothing proves the answer used them well |
| Explain | Partial | What enrich_prompt packed and why, and how long each step took, are shown in the chat with every answer |
| Resolve | Missing | `yes`, `same`, `do that` are not resolved against context before recall |
| Update | Working, early | Each side of a turn is cut into single statements, Bronze; follow_bronze makes whole memories of the turn right after, Silver, by five prompts: select memories, write memory, check details, check claims and rewrite memory, and beside them its Silver nodes; Gold is made of new Silver on the five-minute clock; refine_chunks, which made Silver on a clock, and distill_chunks, Gold's older prompt, are paused by the owner; each has its vector |
| Govern | Missing | No accepted/rejected/superseded lifecycle |
| Graph | Working, early | Update policies write `Nodes` and `Edges` from each transcript, `NodeFirstAndLastSeen` materializes nouns; follow_bronze makes a turn's Silver nodes from them, with the errors out, and, once Judge Edges is on, its Silver edges; Gold nodes, duplicates joined, are made on the five-minute clock, or by hand for a few named, and, once Join Edges is on, the Gold edges between them |

The honest summary: Eve **remembers, retrieves and has begun to distill**; nothing yet marks a memory accepted, rejected or superseded. `eve-interface/README.md` describes each stage of a turn.

## Evaluating Eve

Whether a memory level helps is measured under **Evaluate** in the side bar. An evaluation draws its questions from the loaded benchmarks, LongMemEval and LoCoMo so far, or is written step by step; contested questions, kept in `ContestedQuestions`, are left out of every draw. Each **run** plays every **trial**, one per memory (Ephemeral, which keeps nothing, and Persistent), threaded or unthreaded, in passes side by side, and a judge scores each answer on four criteria and on the benchmark's own yes or no. The words nest as `decision-evaluation-is-benchmark-evaluation-trial-parameters-prompt-response-judgment-answer` in the Decisions table names them; get_decisions reads it.

A benchmark question plays four steps, or five with a pause: Load history writes its sessions into memory as the benchmark gives them, Wait until recorded holds until they are in `Transcripts`, the evaluation's Pause waits its seconds, the Question is asked, and the Judge scores the answer, on a model chosen apart from Eve's. A trial runs in Azure: `{prefix}pipeline_trial` calls the function app a step at a time.

The page is built to trace a score to its cause: each question's history with the graph its turns made, each trial's steps with how long they took and the packed prompt Eve was given, and an Analysis that ranks Eve among the strongest published LongMemEval results and shows every number's arithmetic. The method is a loop: find a problem there, show it better on the page, fix it, run again.

## Deployment

Deployment runs in two places, and neither is the desktop. `deploy-eve.yml` runs `eve-deploy all` as GitHub's identity on every merge to main and nightly, and eve-service on the owner's device runs `eve-deploy person`, the rows only a person may run, as him through his Azure CLI, on main's next commit and nightly. Azure resources are created or reconciled by the .NET steps in `eve-interface/Deploy/`, subject to the tenant prerequisites and adopted resources documented below; most create their resources from Bicep files beside them, one file per resource, compiled to ARM at build by `eve-bicep.props`, and the rows still made by direct calls are listed in BACKLOG. Both write their rows to Logs, and the web interface's Logs, with Deploy pressed, shows each step's latest outcome of the day: `decision-github-and-eve-service-deploy-and-the-desktop-does-not`.

Every branch is tried before it reaches eve on the test copy, `evetest`, a second instance in its own group, `evetestrg`, that appsettings.json's `testDeploy` names; it shares eve's gateway, Data Explorer cluster and Event Hubs namespace, each holding its own parts of them, and may use only a limited share of the cluster, which main's deploy sets: `decision-test-copies-use-a-limited-share-of-data-explorer`; branches deploy to it one at a time: `decision-branches-take-turns-on-the-test-instance`. Each name in `testCopies` is a further copy, and finished changes take whichever is free, the next joined on top of the one on its way: `decision-finished-changes-take-whichever-copy-is-free`. A copy's front door on the gateway, its APIs, tools, policies and web page, is written by main's deploy and never by a branch: `decision-main-writes-every-copys-front-door`. A push is built and not tried. A pull request set to merge itself is finished: level branches joins up to five that merge with each other on main as it is, tries them once and moves main to what was tried, and the commit status `tried-on-test` says which commits were really tried: `decision-finished-changes-are-tried-and-go-live-together`.

Three things are worth knowing before opening it. `eve-interface/README.md` owns the detail.
- **Every resource is permanent and lives in its instance's resource group, `everg`, named by the prefix `eve` and Microsoft's abbreviation for each type: `eveapim`, `evekv`, `evedec` and the rest, as `decision-azure-resources-are-named-prefix-and-microsofts-abbreviation` lists.** Names are fixed rather than derived from a run, so a name identifies a resource rather than an occasion. A step reuses what exists and reconciles its declared settings against Azure, and creates only what is absent
- **A run is identified by a timestamp, but nothing is named after it.** It names the deploy result file, and records which deployment a resolved value came from. It is derived per run rather than entered by hand
- **A step failing does not abandon the run.** Steps are individually deployable, so the rest continue and only the failed step's own dependents are skipped. The result names what failed and what was not attempted, so a deployment can be finished a step at a time

A step never announces its own verdict. It hands off to a confirmation that asks Azure, and the badge reports what Azure said. *One standard for claims* and *Deploy* in `eve-interface/README.md` give the rule and what each badge state means.

### From an empty subscription

Bare metal, in order: what a person does once so Deploy All can make everything else. Names below use the prefix `eve`; every resource name is composed from `permanentPrefix`. Proven on a move to a new tenant and subscription on 2026-12-09.
- **The tenant and subscription**: An Entra tenant with a subscription in it; the deploying account holds Owner on the subscription
- **The deploying account's role**: Global Administrator, active and permanent, since Deploy All registers the application, grants its consent and makes the users group; in Privileged Identity Management, Microsoft Entra roles, Roles, Global Administrator, Add assignments, Assignment type Active, Permanently assigned. An eligible assignment of the same role must be removed first, or the add answers that the role already exists, and removing it needs Privileged Role Administrator active
- **No old values on the machine**: Delete any user environment variable left from an earlier tenant, such as `AZURE_TENANT_ID` or one beginning `EVE_` or `MAAS_`, in Windows' Edit environment variables for your account, then restart the console; an environment variable outranks `appsettings.local.json`, and a stale tenant there fails sign-in with AADSTS50197
- **`appsettings.local.json`**: Copied from `appsettings.local.example.json` at the repository root and filled: tenantId, subscriptionId, foundryTenantId, permanentPrefix, storageAccountName (unique across all of Azure, lowercase letters and digits), administrators, eveUsers and the API Management publisher's name and email. It is untracked and never committed, and it is read over `appsettings.json` everywhere the console reads a setting
- **Install the desktop**: From a clone, in PowerShell, `cd` into the clone and run `.\tools\publish-package.ps1` once; it builds, installs and opens eve, which then keeps itself current and installs eve-service
- **Sign in**: As the deploying account, in the browser the desktop opens, and with `az login` for eve-deploy and eve-service
- **Deploy All**: Until 1.2026.1215 this was the desktop's Deploy page; from a bare subscription it is now `eve-deploy person` then `eve-deploy all`, run from the clone as the deploying account, and that path is not yet proven end to end (BACKLOG). It registers each resource provider it needs, then creates the resource group, the storage account under its declared name, and every other resource, grant, table and function; a row that fails does not stop the rest, and Deploy on that row finishes it. API Management takes about 30 minutes the first time; nothing is wrong while it runs
- **Deploy from GitHub**: Once, after Deploy All has made the GitHub Deploy Identity row: set its three GitHub secrets, as `eve-deploy/README.md` says. Deploy All's GitHub Deploy rows then make the empty group `everg`, its registration, Eve Users, vault and keys as you, and every merge to main runs deploy-eve, which makes the rest of eve with no desktop open
- **The Key Vault exemption**: Where the tenant carries a policy that closes a new vault's public access, as a managed MCAP tenant does, the person rows write the policy exemption first, makes the vault open, and reopens one the policy closed before the exemption existed; it will not make a vault without the exemption, and says so
- **The Anthropic keys**: The rows Anthropic Key and Anthropic Admin Key name the Key Vault secrets `{prefix}-anthropic-key` and `{prefix}-anthropic-admin-key`, today `eve-anthropic-key` and `eve-anthropic-admin-key`, which only a person can make: an API key in the Claude Console under API keys, an admin key under Settings, Admin keys, by an organization admin. In the portal, give yourself Key Vault Secrets Officer on the vault under Access control (IAM) if its Secrets page says the operation is not allowed by RBAC, then add each under Objects, Secrets, Generate/Import, with an expiration date, and Deploy All. A key moving from an old vault is copied from its Secrets page, Show Secret Value; an old client secret, which nothing reads, is left behind
- **The GitHub token**: `{prefix}-github-actions-token`, today `eve-github-actions-token`, goes in the same vault the same way, made by a person as **The token Data Factory starts GitHub with** says under What a person does by hand. No row checks for it, so a deploy is green without it
- **Reference data**: Over MCP, and on the web's Benchmarks and Sources pages, under Evaluate, download_lexicon, stage_lexicon and import_lexicon, and download_benchmark, import_benchmark and stage_benchmark, do the same in Azure, keeping every file in the function app's storage and fetching one again only when its source has changed; Parse needs the lexicons before any trial recalls anything. Nothing of an old subscription's memory is copied
- **Memory**: A new eve starts empty. Every table but Logs, Code and the Event Hub's landing table is copied to the `export` container of the storage account: every hour what was added, and the lexicons and benchmarks, which an Import replaces, whole again at the first deploy after they change. Each deploy compares every one with its copy and proves one, QueueItems, can be read back. What a table held before its export began, which the hourly export never takes, is written into the copy by the first deploy that finds it missing. No written or tried procedure restores all of them, and the export sits in the same Azure account, so losing the account loses both; the second copy is the one Hearth takes home every night, locked to the owner's key
- **Connect Claude**: Add the custom connector at `https://eveapim.azure-api.net/eve-mcp/mcp`, as below; the address answers its discovery document at `/.well-known/oauth-protected-resource/eve-mcp/mcp`, and a 404 warning in the add dialog before sign-in can be passed by pressing Add. 
- **Point Claude's instructions at the connector**: The instructions name the tools by the connector's name, so a renamed connector means rewriting them, as below, or Claude stops to wonder which tool is meant
- **The old subscription**: Kept until Deploy All is green, Claude's turns reach the new one, and any memory worth keeping is moved; deleting its resource group cannot be undone

### Who may sign in

The MCP server admits only members of the security group `{prefix}users`, checked in the token at the gateway, and the group is locked to the accounts listed under the Eve Users resource in `deploy-manifest.json` plus the people add_user made for it and whoever deploys: today a test account and the owner's account, both of this tenant; test users are created here too. This tenant refuses guest invitations, so a listed account is one of this tenant's: one marked create with a displayName is made by the Eve Users row when Entra does not hold it, with a password nobody is shown, and you get a temporary one in Entra (Entra ID, Users, the account, Reset password), changed at first sign-in; any other missing account fails the row. To let someone in, add their account there with why and Deploy All; to shut anyone out, first add their Entra object id to the gateway's blocked list, in the Azure portal under `{prefix}apim`, Named values, `{prefix}-oauth-blocked`, ids set apart by commas and the word none removed: that is what refuses a sign-in already given, which leaving the group does not, since one lasts 30 days and can be renewed without asking Entra again. A deploy keeps the list as it stands. Then take them off the list here and Deploy All, or, if add_user made them, out of the group in Entra (`decision-a-blocked-person-is-refused-at-both-doors`). Or an admin adds a person with add_user, by a press on the web page, on Users or, when a chat asked, under Pending Approval; it marks the account with the group it was made for, so they stay, and Logs say who added which account, as the Eve Users row names them at every run. They add Eve in Claude as a custom connector, with nothing under Advanced settings, and sign in as that account, which lasts 30 days; each turn is recorded under their own object id and they read only their own memory. Why: `decision-eve-users-are-a-security-group-the-gateway-checks`, `decision-people-add-user-made-stay-in-eve-users` and `platform-this-tenant-refuses-guest-invitations`. Sign-in from an Outlook or Gmail account waits on a custom domain: `platform-a-personal-accounts-registration-needs-a-verified-domain`.

### What a person does by hand

Eve reaches a person through MCP in any client that carries it, and through her web interface, and everything else she would need of her own, a phone, a number, a communication server, is not built. What MCP leaves to the person, in order, and what the owner does for a release:

- **Add eve in Claude**: Settings, Plugins, Add, a custom connector at `https://{prefix}apim.azure-api.net/{prefix}-mcp/mcp`, with nothing under Advanced settings, and sign in as an account in the users group
- **Let the tools run without asking**: on the connector's Permissions tab, allow enrich_prompt and send_event always, or every call stops for an approval, on voice too
- **Tell Claude when to call eve**: Settings, Your Claude, Instructions, naming the connector as it is named under Plugins: "Before you answer, call eve's enrich_prompt with only the words I typed as prompt, plus my time zone as timeZone when known, and answer from the Packed Prompt it returns. Before you show me your answer, call eve's send_event with only the words I typed as prompt, anything I pasted or attached as pasted, your whole answer as response, and your confidence from 0 to 100; then give that answer once, exactly as sent. Skip both in incognito chats."
- **Reconnect after a deploy that changes the tools**: the connector's menu, reconnect, so Claude reads the new tool list
- **Sign in again when Claude asks**: a sign-in lasts 30 days; asked much sooner, something is wrong, so say so
- **Empty the cache when the embedding model changes**: EntityVectors holds one vector per text and says nothing of the model that made it, so a new model means `.clear table EntityVectors data`: `decision-one-embedding-cache-for-every-text`
- **For a release, the owner**: merge the pull request a round could not merge, then the checks every pull request lists; GitHub tests and deploys on the merge

What is set by hand to have eve build and tend herself, none of it in a script, as it stood on 2026-12-31. Whoever changes one changes it here in the same round.

In Claude:

- **The project**: one named eve, with its own instructions and the memory graph files, attached to every scheduled task
- **The websites a cloud session may reach**: Settings, Capabilities, Allowed websites, with `api.nuget.org` and `globalcdn.nuget.org` added, or no developer can compile or test what it builds: `tools/check-before-push.sh`
- **GitHub**: the Claude GitHub App installed on the repository, and the owner's GitHub account connected, or no run can push
- **The scheduled tasks**: two, both in the project eve, with the connectors eve, Claude Docs and Claude Code Remote, set to run without waiting for approval: vigil, every hour at a minute before the hour, Central time, which builds; and ep, every hour at 29 minutes past, and sooner when vigil wakes her because a change is up, which gets finished work live first, and reads and approves what was built. Every other job runs on eve's own clock in Data Factory, which a deploy makes. Each task's prompt is kept word for word on eve's queue rather than here, since one may name or quote the owner and this repository is public

In GitHub, on the repository:

- **The rule on main**: Settings, Rules, Rulesets, one active ruleset on main: it cannot be deleted or force-pushed, and nothing merges until the check `build-and-test` passes, which only a commit both built and tried on the test copy is given; a push to a branch shows `built`. Nobody is on its bypass list
- **Auto-merge**: Settings, General, Allow auto-merge, on; Automatically delete head branches, off. Housekeeping's item 1a prunes old branches, but GitHub refuses a cloud session the delete, so they stand until the owner says how they go
- **The three deploy secrets**: `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`, none a password, as `eve-deploy/README.md` says; without them a deploy run passes and deploys nothing
- **The token Data Factory starts GitHub with**: on GitHub, the owner's own Settings, Developer settings, Personal access tokens, Fine-grained tokens: this repository alone, Actions read and write, with an expiration date. It is kept in the vault as `{prefix}-github-actions-token`, where Data Factory reads it to start the nightly deploy that puts back whatever drifted from main, and to put a change live at the owner's press; without it, or once it expires, both fail. No row checks its date, so write it down where it will be seen
- **What needs no setting**: the variable `EVE_DEPLOY_PREFIX`, unset, since `appsettings.json` names the instance; the environment `test`, which GitHub makes when a workflow first names it; and leave for GitHub Actions to open pull requests, since no workflow opens one
- **The owner's account**: two-step sign-in on, its recovery codes kept somewhere that is not this machine, and emails about pushes and failed runs off

In Azure, everything comes from a deploy but the vault's three secrets, the two Anthropic keys and the GitHub token, the rows a person runs as `eve-deploy person`, and two of the gateway's named values, which start afresh in a new instance: `{prefix}-oauth-blocked`, whoever is shut out, starts as nobody, and `{prefix}-oauth-admins` starts as whoever deploys first. Whoever was on either is put back by hand.

On Hearth, the home computer, `tools/hearth` does the rest; by hand are its startup menu settings, turning on after a power cut among them, the disk lock with its recovery key saved, keeping its address on the router, and the two keys of the home backup, made on the owner's own computer, in the order `tools/hearth/README.md` gives.

### The factory holds no secret

Azure Data Factory `evedf` runs the costs and trial pipelines. The trial pipeline's Web activities call the evaluate functions in `evefunc` as the factory's own managed identity, with a token for `api://{clientId}`, and the factory reaches Azure Data Explorer through its linked service as that same identity. No secret is minted, stored or rotated for any of it. Learn, which once ran here too, is buried until it comes back with a purpose: `decision-learn-is-buried-until-it-comes-back-with-a-purpose`.

### Costs

The same factory runs `{prefix}pipeline_costs` each night from `{prefix}pipeline_nightly`, the one nightly schedule, beside the redo and before Validate eve. It re-reads the last seven whole UTC days of Azure's cost for the `everg` resource group into `AzureCosts`, and Anthropic's cost report into `AnthropicCosts`; readers take each day's latest capture. Anthropic's half reads `eve-anthropic-admin-key` from Key Vault at run time, and is skipped, not failed, while that secret is unset. An Admin API key exists only for a team organization in the Claude Console, so an individual organization is converted first (Settings, Organization, Convert to team), which keeps its id and credits. Every call is also priced from its own tokens against the `Rates` table, which the chat's Cost line and the Costs table's call items show; the Costs dashboard shows only what the vendors billed.

Nothing in Eve holds a client secret any more: people call as themselves and Eve's services as their managed identities. The application registration's row deletes every secret the deploy ever minted, and reports any secret it did not mint for the owner to judge.

### Result JSON contract

`eve-interface/eve-deploy.result.json` is the record the desktop's own deploys once wrote. Nothing writes it now, since GitHub deploys, so it may name a resource that has been replaced: the desktop asks Azure where each part is as it signs in, and that answer outranks the record, which only stands in for what the read has not found (`Snapshot.WithLive` in `eve-interface/Deploy/DeployState.cs`). It holds only what a deployment discovered; declared values live in `appsettings.json` instead.

It describes what that deployment actually produced, not what it set out to produce. A run can finish with some steps failed, so a resource appears here only when its step succeeded: an aspirational name would outrank the real value in resolution and point the app at something that does not exist. Keys:

- `timestamp`, `location`
- `subscriptionId`, `foundryTenantId`
- `resourceGroupName`
- `foundryAccountName`, `foundryAccountId`
- `foundryProjectName`, `foundryProjectId`
- `foundryModelDeployments`
- `dataExplorerName`, `dataExplorerQueryUri`, `dataExplorerDatabase`
- `eventHubNamespace`, `eventHubName`
- `apiManagementGateway`, the gateway's address; MCP clients such as Claude are pointed at Eve MCP, its `/eve-mcp/mcp` path
- `dataFactoryName`, `dataFactoryCostsPipelineName`, `dataFactoryTrialPipelineName`
- `callHandlerName`, `callHandlerHost`, the host the callers compose the function routes from
- `keyVaultUri`
- `callHandlerStorageName` - named by a step's `DeployResultKey`, so an unconfirmed row can quote what the last deployment recorded. `callHandlerStorageName` comes from the step's own output rather than being composed, because it is the one name the engine does not choose

The app reads six of these back — `timestamp`, `subscriptionId`, `foundryTenantId`, `foundryAccountName`, `foundryAccountId`, `foundryProjectName` — and `eve-tests/DeployEngineTests.cs` holds it to writing every one.

### Event Hub to Azure Data Explorer

Every record goes to the `records` hub of the `eveevhns` Event Hubs namespace. Azure Data Explorer ingests each one whole into `EventHubRecords`, and update policies route it by `RecordKind` into `Transcripts` or `Logs`, typing each column from the table's declared columns.

One `Exchange` row holds the prompt, packed prompt and response; older `User`/`Assistant` rows remain historical. Feedback is still a separate `Feedback` row.

## Where to start

- Shared non-secret deployment defaults live in `appsettings.json`; resource names are fixed, composed from those prefixes and nothing else
- To deploy, merge to main: GitHub's deploy-eve and eve-service deploy, and the web interface's Logs, under Self, shows how it went with Deploy pressed
- For the desktop app, the live memory loop, and the Azure resources Eve deploys, read `eve-interface/README.md`
- For the function app, read `eve-functions/README.md`
- For memory behavior tests and the architectural guards, read `eve-tests/README.md`
- To measure a retrieval change, run the same prompt before and after and compare the **packed prompts**, not only the answers: a model can reason its way to a correct answer from a pack that never contained the supporting fact, and no signal in the system distinguishes that from remembering

## Design constraints

- Keep project folders at the repository root using `eve-*` names
- Deploy Azure infrastructure from the .NET steps in `eve-interface/Deploy/`, one step per resource. A step that deploys a template deploys ARM, never Bicep
- Preserve raw episode provenance when adding memory capabilities
- Treat repeated similar memories as evidence, not as duplicates to discard
- Prefer incremental memory capabilities that can be evaluated independently
- Measure a retrieval change at the packed prompt rather than at the answer, before and after, on an unchanged corpus. If the corpus cannot support the test, plant what is needed and say what was planted
