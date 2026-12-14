# eve-deploy

Deploy All without the desktop. GitHub runs it to deploy the instance named by appsettings.json's `gitHubDeploy`, eve, into a resource group of its own, while the desktop's instance, maas, runs untouched: `eve-documentation/DECISIONS.md#decision-github-deploys-a-second-instance-beside-the-desktops`.

- `Program.cs` - the commands
- `DeployAll.cs` - the manifest's rows in its order, built by `DeployStepCatalog` and ordered by `DeployScheduler`, the same classes the desktop's Deploy page runs, linked through `eve-linked-source.props`
- `CheckNames.cs` - each globally unique name asked of public DNS before a run
- `.github/workflows/deploy-eve.yml` - `names`, then `all`, on every merge to main and on demand
- `.github/workflows/deploy-web-interface.yml` - the web interface's page, put to the desktop instance's gateway on every merge to main that changes it

## Commands

- **all**: `eve-deploy all <folder or none>` runs every row a workflow may run, writes `eve-deploy-run.json` and `eve-deploy-run.md` to the folder, and sends its lines to the instance's own Logs through its records hub; `EVE_DEPLOY_PREFIX` names another instance and `EVE_DEPLOY_ONLY` narrows the run to some row ids, the others taken as done
- **names**: `eve-deploy names` fails when a name the instance would take answers in DNS and is not the instance's own
- **web-interface**: `eve-deploy web-interface <folder>` writes the page's policy and its resource id for the workflow to put

## What stays with the desktop

A row marked `needsPerson` in `deploy-manifest.json` writes the directory, a secret's value or the owner's computer, which no workflow identity may do, so the desktop's Deploy All runs it as the owner and a headless run counts it done. For the instance GitHub deploys, the rows under GitHub Deploy Identity do it: its application registration and Eve Users group, its empty resource group tagged with their ids and the API Management publisher, its vault with the policy exemption only the owner may write, and the identity's two roles on that group alone.

## One-time setup

The secrets `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID` are set once, as the GitHub Deploy Identity row's description says: the client id from that row, the others from `appsettings.local.json`. They are secrets, though none is a password, because the repository is public and a variable shows in a run's log.
