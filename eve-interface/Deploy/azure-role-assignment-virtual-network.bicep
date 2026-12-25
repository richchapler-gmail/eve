// One role on a virtual network, under the name the deploy composes, for a further test copy, whose app joins the first copy's network.
metadata description = 'A role assignment scoped to a virtual network; the Role Assignment rows deploy it only for a role the principal does not hold.'

param targetName string
param assignmentName string
param roleDefinitionId string
param principalId string
param principalType string

resource target 'Microsoft.Network/virtualNetworks@2024-05-01' existing = {
  name: targetName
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
