# eve-deploy

The steps of Deploy All that GitHub runs instead of the desktop, so a merge to main reaches Azure with no desktop open. They move one at a time, each proven before the next: `eve-documentation/DECISIONS.md#decision-deploy-all-moves-to-github-one-step-at-a-time`.

- `Program.cs` - one command per step that has moved; each writes what its workflow puts to Azure, from the same eve-interface code Deploy All runs, linked through `eve-linked-source.props`
- `github-deploy-identity.json` - the ARM template for the identity GitHub signs in as: a managed identity, `{prefix}githubdeploy`, that trusts only this repository's main branch, with only the roles its steps need
- `.github/workflows/deploy-web-interface.yml` - the web interface's page, put to the gateway on every merge to main that changes it

## Steps that have moved

- **Web interface page**: `eve-deploy web-interface <folder>`, put to the gateway by the workflow deploy web interface; its role is API Management Service Contributor on `{prefix}apimanagement`

## One-time setup

Done once by the owner, after Deploy All has made the gateway, and again only if the identity is deleted. Until it is done the workflow runs and deploys nothing.

1. **Make the identity**: In the Azure portal, search for Deploy a custom template, choose Build your own template in the editor, paste `github-deploy-identity.json` and Save. Choose the resource group named by the prefix, `maas`, and enter this repository as owner/name. Review + create, then copy clientId from the deployment's Outputs
2. **Give GitHub its ids**: In this repository on GitHub, Settings, Secrets and variables, Actions, New repository secret, three times: `AZURE_CLIENT_ID`, the clientId just copied; `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`, from `appsettings.local.json`. They are secrets, though none is a password, because the repository is public and a variable shows in a run's log
3. **Run it once**: Actions, deploy web interface, Run workflow on main, then open the web page and check its header shows the newest build

When a later step moves to GitHub and needs another role, its round adds the role to `github-deploy-identity.json` and the owner deploys the template again the same way.
