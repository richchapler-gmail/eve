# eve-deploy

Deploy All without the desktop. GitHub runs it to deploy the instance named by appsettings.json's `gitHubDeploy`, eve, into a resource group of its own, while the desktop's instance, maas, runs untouched: `eve-documentation/DECISIONS.md#decision-github-deploys-a-second-instance-beside-the-desktops`.

- `Program.cs` - the commands
- `DeployAll.cs` - the manifest's rows in its order, built by `DeployStepCatalog` and ordered by `DeployScheduler`, the same classes eve-deploy's `person` runs on the owner's device, linked through `eve-linked-source.props`
- `CheckNames.cs` - each globally unique name asked of public DNS before a run
- `.github/workflows/deploy-eve.yml` - `names`, then `all`, on every merge to main and on demand
- `.github/workflows/deploy-web-interface.yml` - the web interface's page, put to the desktop instance's gateway on every merge to main that changes it

## Commands

- **all**: `eve-deploy all <folder or none>` runs every row a workflow may run, writes `eve-deploy-run.json` and `eve-deploy-run.md` to the folder, and sends its lines to the instance's own Logs through its records hub; `EVE_DEPLOY_PREFIX` names another instance and `EVE_DEPLOY_ONLY` narrows the run to some row ids, the others taken as done
- **names**: `eve-deploy names` fails when a name the instance would take answers in DNS and is not the instance's own
- **web-interface**: `eve-deploy web-interface <folder>` writes the page's policy and its resource id for the workflow to put
- **copy-data**: `eve-deploy copy-data <prefix to copy from> [time, UTC]` copies every Data Explorer table of that instance into this one, with its update policies off, checks each table against what the source gave it, and writes the result to the run's summary page and this instance's Logs; with a time it copies only the rows the source took in after it

## What stays with the desktop

A row marked `needsPerson` in `deploy-manifest.json` writes the directory, a secret's value or the owner's computer, which no workflow identity may do, so the desktop's Deploy All runs it as the owner and a headless run counts it done. For the instance GitHub deploys, the rows under GitHub Deploy Identity do it: its application registration and Eve Users group, its empty resource group tagged with their ids and the API Management publisher, its vault with the policy exemption only the owner may write, and the identity's two roles on that group alone.

## One-time setup

The secrets `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID` are set once, as the GitHub Deploy Identity row's description says: the client id from that row, the others from `appsettings.local.json`. They are secrets, though none is a password, because the repository is public and a variable shows in a run's log.

## Moving to a new instance

1. Deploy the new instance: its gitHubDeploy names in appsettings.json, a merge to main, and the desktop's Deploy All for its person rows
2. Name the old instance in appsettings.json's copyFrom, its prefix, vault, Data Explorer address and database; the desktop's Deploy All then copies its Anthropic keys and, in the row Data Explorer Copy, every table, as the owner
3. Or, where GitHub's identity can read the old Data Explorer, run the copy into eve workflow with from set to the old prefix; either is safe to run again, since each table's copy is tagged and refused a second time
4. Switch the desktop and the connector to the new instance, then run the workflow again with since set to the time of step 3, for the rows the old one took in meanwhile
5. Delete the old resource group once the new one answers a turn and a deploy without it
