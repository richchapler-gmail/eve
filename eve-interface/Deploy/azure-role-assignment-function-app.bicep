// One role on a Function App, under the name the deploy composes, so a run that finds the role held never writes a second assignment.
metadata description = 'A role assignment scoped to a Function App; the Role Assignment rows deploy it only for a role the principal does not hold.'

param targetName string
param assignmentName string
param roleDefinitionId string
param principalId string
param principalType string

resource target 'Microsoft.Web/sites@2024-04-01' existing = {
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
