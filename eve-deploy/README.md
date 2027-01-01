# eve-deploy

Deploy All. GitHub runs it on every merge to main and nightly to deploy the instance named by appsettings.json's `gitHubDeploy`, eve, into its own resource group; the old maas instance is deleted: `decision-github-deploys-a-second-instance-beside-the-desktops`.

- `Program.cs` - the commands
- `DeployAll.cs` - the manifest's rows in its order, built by `DeployStepCatalog` and ordered by `DeployScheduler`, the same classes eve-deploy's `person` runs on the owner's device, linked through `eve-linked-source.props`
- `LoadBackupCopy.cs`, `ParquetFooter.cs` - the backup copy loaded beside the live tables and counted
- `IndexCode.cs` - eve's own code read into cards for find_code after each deploy, with no model: `decision-the-code-index-is-made-from-the-code-at-every-deploy`
- `CheckNames.cs` - each globally unique name asked of public DNS before a run
- `.github/workflows/deploy-eve.yml` - `names`, then `all`, on every merge to main and on demand

## Commands

- **all**: `eve-deploy all <folder or none>` runs every row a workflow may run, writes `eve-deploy-run.json` and `eve-deploy-run.md` to the folder, and sends each row's outcome, with the whole story of a row that failed or ran twice, to the instance's own Logs through its records hub, or, on a try of a test copy, to `eve-deploy-lines.jsonl` in the folder for main to send; `EVE_DEPLOY_PREFIX` names another instance and `EVE_DEPLOY_ONLY` narrows the run to some row ids, the others taken as done. A test copy's run leaves its front door on the shared gateway alone; main's deploy writes it, with `EVE_DEPLOY_WRITES_FRONT_DOOR` set, the first copy's before the live eve's and the further copies' after. When the first copy itself is broken its front door fails and the live deploy waits on it, a back-out too: run the workflow deploy eve by hand on main with the prefix filled in, `eve`, which skips every copy's front door and deploys the live eve whole
- **names**: `eve-deploy names` fails when a name the instance would take answers in DNS and is not the instance's own
- **try-lines**: `eve-deploy try-lines <the lines a try kept>`, run on main by the workflow tries to logs once a try has ended, sends to Logs what the try kept beside its run, as text from the source github try, since a try may not write there itself: `decision-main-writes-a-trys-lines-to-logs`
- **person**: `eve-deploy person <folder or none>` runs only the rows a person must run, as the owner on his device; eve-service runs it there
- **sign-in**: `eve-deploy sign-in` opens the browser sign-in that `person` and `service-failure` then use silently; the tray's Sign In runs it
- **approvals**: `eve-deploy approvals` prints the yes-or-no questions waiting on the person signed in, asked of the function app's get_approvals as that person; eve-service's panel runs it as it opens
- **answer-approval**: `eve-deploy answer-approval <answer as json>` sends that person's Yes or No on one of them to answer_approval, with the words they were shown; it fails with eve's own reason when it is not saved
- **load-backup-copy** and **drop-backup-copy**: `eve-deploy load-backup-copy <folder> [--keep]`, run by the owner on their computer after `restore-backup.ps1 -KeepOutput`, loads the unlocked copy into `RestoreCheck_` tables beside the live ones, leaves out every erased id, counts the rows against the files, drops the tables and fails on a mismatch; `drop-backup-copy` drops any left behind: **The home backup** in `tools/hearth/README.md`
- **health**: `eve-deploy health`, run by deploy-eve.yml after every deploy, asks the MCP server's sign-in discovery, the web page, the function app and Data Explorer, then has the instance answer a question and triage its errors, whose own line is read back from Logs, and on main reads whether the last half hour's real prompts kept their memory, and fails the deploy when one does not or the line never comes. The test copy is also used, each time with a right answer known beforehand:
  - **Remembering**: it is told plain facts, one of them new on every try, is asked for that one, which must be among the memories it brings back, and is asked for two in one message
  - **Judging**: short sayings are judged as real memories are, and a joke must be filed as one
  - **Silver and Gold**: a turn is followed into Silver and its nodes, and a Gold is kept and read back
  - **What must be refused**: an ask from a chat starts only at the page's press, and an erase with its lock on and a developer's sign-in out of its bounds are turned away
  - **Pages**: a prompt is tried, a spoken call is recorded, and the queries behind the graph, the queue and the turns with no Silver yet run over made-up rows
- **front-door**: `eve-deploy front-door`, run by deploy-eve.yml on main once the first copy's front door is written and before the live eve's is, uses it as a chat and a browser would: every tool this build offers is on it, a caller with no sign-in is answered 401 and told where to sign in, and the web page and its files are this build's. What does not work fails the deploy there, so the live eve keeps what she had; when the check itself is wrong, the way round is the one under **all**
- **check-governance**: `eve-deploy check-governance` reads every tracked file for a private detail, a key, who said what when and words not fit to publish, prints each finding and fails on any; `check-before-push.sh` runs it before a push and GitHub on every branch, so a finding stops a change before it is live
- **test-report**: `eve-deploy test-report <results folder>` writes GitHub's test run on main, and the governance audits, to Logs as Type test
- **pull-requests**: `eve-deploy pull-requests <list path>` writes the open pull requests and each one's build and test to Logs as Type test, for In Flight, then starts the errors job when Data Factory's five-minute clock has stopped
- **service-info** and **service-failure**: `eve-deploy service-info "<what happened>"` writes one INFO row of Type service to Logs, and `service-failure` one ERROR row, run by eve-service on its device; `service-started` is the older name of `service-info`
- **approved-changes** and **line-info**: `eve-deploy approved-changes <file>` writes the changes the owner approved by his own press to the file, a line each, and `eve-deploy line-info "<what happened>"` writes one INFO row of Type deploy to Logs, both run by the workflow put approved live: `decision-a-press-puts-its-pull-request-in-line`
- **line-failure**: `eve-deploy line-failure "<reason>"`, run by the workflow level branches when it fails on main, writes why finished changes stopped going live to Logs as an ERROR of Type deploy
- **update-desktop**: `eve-deploy update-desktop`, run by eve-service while the desktop is closed, pulls the clone beside `eve-installed` to the newest push, packages it with `tools/publish-package.ps1` as the desktop's Update does, and installs the App Installer file when it is newer than the installed build
- **copy-data**: `eve-deploy copy-data <prefix to copy from> [time, UTC]` copies every Data Explorer table of that instance into this one, with its update policies off, checks each table against what the source gave it, and writes the result to the run's summary page and this instance's Logs; with a time it copies only the rows the source took in after it

## What a person runs

A row marked `needsPerson` in `deploy-manifest.json` writes the directory, a secret's value or the owner's computer, which no workflow identity may do, so `eve-deploy person` runs it as the owner, through eve-service on the owner's device, and a headless run counts it done. For the instance GitHub deploys, the rows under GitHub Deploy Identity do it: its application registration and Eve Users group, its empty resource group tagged with their ids and the API Management publisher, its vault with the policy exemption only the owner may write, and the identity's two roles on that group alone. Each test copy's rows make the same for it, and an identity of its own, `Test Deploy Own Identity`, that lives in the live eve's group, where it may not write itself, holds that copy's part alone and writes nothing on the gateway; main's deploy writes each copy's data connection; a try signs in as it only once its client id is a secret of GitHub's environment test: `decision-each-test-copy-signs-in-as-itself`.

GitHub Deploy Trusts is the first row of every run on GitHub: it reads who the live eve's deploy identity trusts, and anybody beside this repository's main branch and test environment, or a list that cannot be read, stops the deploy and is named: `decision-the-live-deploy-identity-trusts-only-who-is-declared`.

Group Access reads the managed identities and role assignments in her group and in each test copy's, and fails main's deploy, naming each one `deploy-manifest.json` does not declare; a copy's try only says what it found: `decision-every-group-names-who-nobody-declared`.

## One-time setup

The secrets `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID` are set once, as the GitHub Deploy Identity row's description says: the client id from that row, the others from `appsettings.local.json`. They are secrets, though none is a password, because the repository is public and a variable shows in a run's log.

## Moving to a new instance

1. Deploy the new instance: its gitHubDeploy names in appsettings.json, a merge to main, and `eve-deploy person` for its person rows
2. Name the old instance in appsettings.json's copyFrom, its prefix, vault, Data Explorer address and database; `eve-deploy person` then copies its Anthropic keys and, in the row Data Explorer Copy, every table, as the owner
3. Or, where GitHub's identity can read the old Data Explorer, run the copy into eve workflow with from set to the old prefix; either is safe to run again, since each table's copy is tagged and refused a second time
4. Switch the connector to the new instance, then run the workflow again with since set to the time of step 3, for the rows the old one took in meanwhile
5. Delete the old resource group once the new one answers a turn and a deploy without it
