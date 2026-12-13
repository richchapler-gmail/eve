# eve-deploy

The steps of Deploy All that GitHub runs instead of the desktop, so a merge to main reaches Azure with no desktop open. They move one at a time, each proven before the next: `eve-documentation/DECISIONS.md#decision-deploy-all-moves-to-github-one-step-at-a-time`.

- `Program.cs` - one command per step that has moved; each writes what its workflow puts to Azure, from the same eve-interface code Deploy All runs, linked through `eve-linked-source.props`
- `.github/workflows/deploy-web-interface.yml` - the web interface's page, put to the gateway on every merge to main that changes it

## Steps that have moved

- **Web interface page**: `eve-deploy web-interface <folder>`, put to the gateway by the workflow deploy web interface; its role is API Management Service Contributor on `{prefix}apimanagement`

## One-time setup

Deploy All makes the identity GitHub signs in as, the row GitHub Deploy Identity: a managed identity, `{prefix}githubdeploy`, that trusts only the main branch of the GitHub repository this clone came from, and the row Role Assignment GitHub Deploy API Management gives it its one role. What the app cannot do, because it cannot reach GitHub, the owner does once, and again only if the identity is remade. Until then the workflow runs and deploys nothing.

1. **Copy the client id**: After Deploy All, from the GitHub Deploy Identity row's Client ID, or its success line in the deploy log
2. **Give GitHub its ids**: In this repository on GitHub, Settings, Secrets and variables, Actions, New repository secret, three times: `AZURE_CLIENT_ID`, the client id just copied; `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`, from `appsettings.local.json`. They are secrets, though none is a password, because the repository is public and a variable shows in a run's log
3. **Run it once**: Actions, deploy web interface, Run workflow on main, then open the web page and check its header shows the newest build

When a later step moves to GitHub and needs another role, its round declares the grant in `deploy-manifest.json` beside the others, and Deploy All gives it.
