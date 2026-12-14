// The vault holding the Anthropic keys, every reader granted by a role, so the access-policy model is off; its settings are the manifest's, passed in.
metadata description = 'The Key Vault alone; its secrets are put by a person, and its policy exemption is written before it by DeployKeyVault.'

param vaultName string
param location string
param tenantId string
param skuName string
param enableRbacAuthorization bool
param enableSoftDelete bool
param softDeleteRetentionInDays int
param publicNetworkAccess string
param networkDefaultAction string

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: vaultName
  location: location
  properties: {
    tenantId: tenantId
    sku: {
      family: 'A'
      name: skuName
    }
    enableRbacAuthorization: enableRbacAuthorization
    enableSoftDelete: enableSoftDelete
    softDeleteRetentionInDays: softDeleteRetentionInDays
    publicNetworkAccess: publicNetworkAccess
    networkAcls: {
      defaultAction: networkDefaultAction
      bypass: 'AzureServices'
    }
  }
}
