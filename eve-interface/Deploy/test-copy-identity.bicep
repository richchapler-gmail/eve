// The identity a test copy's own try signs in as, with no stored password: it trusts the repository's test environment and never main.
// decision-each-test-copy-signs-in-as-itself
metadata description = 'The identity GitHub signs in as to deploy one test copy; its roles are granted by the Role Assignment Test Copy rows.'

param identityName string
param location string

@description('The repository\'s test environment as GitHub names it in a token, repo:owner/name:environment:test, which a dated branch deploys through.')
param testSubject string

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: identityName
  location: location
}

// One file with the identity, since a credential cannot exist without the identity it belongs to.
resource test 'Microsoft.ManagedIdentity/userAssignedIdentities/federatedIdentityCredentials@2023-01-31' = {
  parent: identity
  name: 'test'
  properties: {
    issuer: 'https://token.actions.githubusercontent.com'
    subject: testSubject
    audiences: [
      'api://AzureADTokenExchange'
    ]
  }
}
