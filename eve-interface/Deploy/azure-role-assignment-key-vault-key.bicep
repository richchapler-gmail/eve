// One role on one Key Vault key, for a grant that must reach that key and nothing else in the vault.
metadata description = 'A role assignment scoped to one key in a Key Vault; the Role Assignment rows deploy it only for a role the principal does not hold.'

param targetName string
param childName string
param assignmentName string
param roleDefinitionId string
param principalId string
param principalType string

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' existing = {
  name: targetName
}

resource target 'Microsoft.KeyVault/vaults/keys@2023-07-01' existing = {
  parent: vault
  name: childName
}

resource assignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: target
  name: assignmentName
  properties: {
    roleDefinitionId: roleDefinitionId
    principalId: principalId
    principalType: principalType
  }
}
