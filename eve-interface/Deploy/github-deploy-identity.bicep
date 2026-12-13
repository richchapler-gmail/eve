// The identity GitHub signs in as to deploy, with no stored password: a managed identity that trusts only the repository's main branch.
// eve-documentation/DECISIONS.md#decision-deploy-all-moves-to-github-one-step-at-a-time
metadata description = 'The identity GitHub signs in as to deploy; its roles are granted by the Role Assignment GitHub Deploy rows.'

param identityName string
param location string

@description('The repository\'s main branch as GitHub names it in a token, repo:owner/name:ref:refs/heads/main.')
param subject string

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: identityName
  location: location
}

// One file with the identity, since a credential cannot exist without the identity it belongs to.
resource main 'Microsoft.ManagedIdentity/userAssignedIdentities/federatedIdentityCredentials@2023-01-31' = {
  parent: identity
  name: 'main'
  properties: {
    issuer: 'https://token.actions.githubusercontent.com'
    subject: subject
    audiences: [
      'api://AzureADTokenExchange'
    ]
  }
}
