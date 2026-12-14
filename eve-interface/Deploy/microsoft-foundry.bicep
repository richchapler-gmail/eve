// The Foundry account the project and the model deployments hang off, reached by identity only, so key authentication is disabled.
metadata description = 'The Foundry account alone; its project is microsoft-foundry-project.bicep and each model deployment microsoft-foundry-model.bicep.'

param accountName string
param location string

resource account 'Microsoft.CognitiveServices/accounts@2025-06-01' = {
  name: accountName
  location: location
  kind: 'AIServices'
  sku: {
    name: 'S0'
  }
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    customSubDomainName: accountName
    allowProjectManagement: true
    disableLocalAuth: true
    publicNetworkAccess: 'Enabled'
  }
}
