// The Foundry project on the account, which needs its own identity for the account to admit it.
metadata description = 'The Foundry project alone, on the account microsoft-foundry.bicep makes.'

param accountName string
param projectName string
param location string

resource account 'Microsoft.CognitiveServices/accounts@2025-06-01' existing = {
  name: accountName
}

resource project 'Microsoft.CognitiveServices/accounts/projects@2025-06-01' = {
  parent: account
  name: projectName
  location: location
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    displayName: projectName
    description: 'Eve Microsoft Foundry project.'
  }
}
